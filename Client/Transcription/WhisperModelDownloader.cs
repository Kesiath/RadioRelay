using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Shared.Diagnostics;

namespace RadioRelay.Client.Transcription
{
    /// <summary>Progress of a model download, reported at a throttled interval.</summary>
    /// <param name="BytesReceived">Bytes on disk, including any resumed prefix.</param>
    /// <param name="TotalBytes">Expected total from the catalogue.</param>
    /// <param name="Stage">Short label for the UI, e.g. "Downloading" or "Verifying".</param>
    public readonly record struct ModelDownloadProgress(long BytesReceived, long TotalBytes, string Stage)
    {
        public double Fraction => TotalBytes <= 0 ? 0d : Math.Clamp(BytesReceived / (double)TotalBytes, 0d, 1d);

        public int Percent => (int)Math.Round(Fraction * 100);

        public string Describe() =>
            $"{Stage} — {BytesReceived / (1024d * 1024d):0} / {TotalBytes / (1024d * 1024d):0} MB ({Percent}%)";
    }

    public sealed record ModelDownloadResult(bool Success, string Error)
    {
        public static readonly ModelDownloadResult Ok = new(true, "");
        public static ModelDownloadResult Failed(string error) => new(false, error);
    }

    /// <summary>
    /// Downloads a Whisper model, resuming an interrupted attempt and proving the
    /// bytes before they are handed to a native library.
    /// <para>
    /// Whisper.net ships its own downloader, but it returns a bare stream with no
    /// progress, no resume and no checksum, none of which is acceptable for a
    /// several-hundred-megabyte download over a home connection.
    /// </para>
    /// </summary>
    public sealed class WhisperModelDownloader
    {
        /// <summary>Progress is coalesced to this interval; per-chunk would flood the UI thread.</summary>
        public static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

        private const int BufferSize = 1 << 16;

        private readonly WhisperModelStore _store;
        private readonly Func<HttpClient> _clientFactory;
        private readonly Func<WhisperModelTier, string> _resolveUrl;

        /// <param name="resolveUrl">
        /// Where to fetch a tier from. Defaults to the pinned Hugging Face URL; tests
        /// point it at a loopback server so resume and checksum handling are exercised
        /// for real rather than mocked.
        /// </param>
        public WhisperModelDownloader(
            WhisperModelStore store,
            Func<HttpClient>? clientFactory = null,
            Func<WhisperModelTier, string>? resolveUrl = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _clientFactory = clientFactory ?? (() => new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
            _resolveUrl = resolveUrl ?? (tier => tier.DownloadUrl);
        }

        /// <summary>
        /// Fetches a tier if it is not already installed. Cancellation keeps the partial
        /// file so a later attempt can resume it; a checksum failure deletes everything.
        /// </summary>
        public async Task<ModelDownloadResult> DownloadAsync(
            WhisperModelTier tier,
            IProgress<ModelDownloadProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (tier == null) throw new ArgumentNullException(nameof(tier));

            try
            {
                if (_store.IsInstalled(tier)) return ModelDownloadResult.Ok;

                _store.EnsureDirectories();

                var final = _store.ModelPath(tier);
                var partial = _store.PartialPath(tier);

                // A complete but unverified file, e.g. after a crash between move and marker.
                if (File.Exists(final))
                {
                    progress?.Report(new ModelDownloadProgress(tier.SizeBytes, tier.SizeBytes, "Verifying"));
                    if (await _store.VerifyAsync(tier, cancellationToken).ConfigureAwait(false))
                        return ModelDownloadResult.Ok;
                    _store.Remove(tier);
                }

                if (!TryCheckFreeSpace(final, tier.SizeBytes, out var spaceError))
                    return ModelDownloadResult.Failed(spaceError);

                await FetchAsync(tier, partial, progress, cancellationToken).ConfigureAwait(false);

                progress?.Report(new ModelDownloadProgress(tier.SizeBytes, tier.SizeBytes, "Verifying"));

                var actual = await WhisperModelStore
                    .ComputeSha256Async(partial, cancellationToken)
                    .ConfigureAwait(false);

                if (!string.Equals(actual, tier.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    // Never hand an unverified blob to a native library. Both files go,
                    // so a corrupt mirror cannot poison the next attempt's resume.
                    TryDelete(partial);
                    _store.Remove(tier);
                    return ModelDownloadResult.Failed(
                        $"The downloaded {tier.DisplayName} model failed its checksum and was discarded.");
                }

                File.Move(partial, final, overwrite: true);
                _store.WriteMarker(tier, new FileInfo(final));
                return ModelDownloadResult.Ok;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ClientDiagnostics.Current?.LogException(
                    ErrorCodes.ClientTranscriptionModelFailure, "model download failed", ex);
                return ModelDownloadResult.Failed(ex.Message);
            }
        }

        private async Task FetchAsync(
            WhisperModelTier tier,
            string partial,
            IProgress<ModelDownloadProgress>? progress,
            CancellationToken cancellationToken)
        {
            var existing = new FileInfo(partial);
            var resumeFrom = existing.Exists ? existing.Length : 0L;
            if (resumeFrom > tier.SizeBytes) resumeFrom = 0L;

            using var client = _clientFactory();
            using var request = new HttpRequestMessage(HttpMethod.Get, _resolveUrl(tier));
            if (resumeFrom > 0) request.Headers.Range = new RangeHeaderValue(resumeFrom, null);

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // A server that ignores the range header answers 200 with the whole file,
            // so the partial has to be discarded rather than appended to.
            var append = resumeFrom > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!append) resumeFrom = 0;

            var received = resumeFrom;
            progress?.Report(new ModelDownloadProgress(received, tier.SizeBytes, "Downloading"));

            await using var source = await response.Content
                .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(
                partial,
                append ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                useAsync: true);

            var buffer = new byte[BufferSize];
            var lastReport = DateTime.UtcNow;

            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;

                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                var now = DateTime.UtcNow;
                if (now - lastReport >= ProgressInterval)
                {
                    lastReport = now;
                    progress?.Report(new ModelDownloadProgress(received, tier.SizeBytes, "Downloading"));
                }
            }

            progress?.Report(new ModelDownloadProgress(received, tier.SizeBytes, "Downloading"));
        }

        /// <summary>
        /// Fails fast on a full disk rather than part-way through several hundred
        /// megabytes. Unknown drives are allowed through rather than blocked.
        /// </summary>
        internal static bool TryCheckFreeSpace(string path, long required, out string error)
        {
            error = "";
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return true;

                var available = new DriveInfo(root).AvailableFreeSpace;
                var needed = (long)(required * 1.1);
                if (available >= needed) return true;

                error = string.Format(
                    CultureInfo.CurrentCulture,
                    "Not enough free space on {0}: {1:0} MB needed, {2:0} MB available.",
                    root,
                    needed / (1024d * 1024d),
                    available / (1024d * 1024d));
                return false;
            }
            catch (Exception)
            {
                // Network or virtual drives cannot always report free space.
                return true;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
