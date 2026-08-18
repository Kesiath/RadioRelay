using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Shared.Diagnostics;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Owns the on-disk layout for transcription: model files, the extracted native
    /// runtime, and comms logs. Everything lives beside settings.json so a user only
    /// ever has one RadioRelay folder to find, back up, or delete.
    /// </summary>
    public sealed class WhisperModelStore
    {
        /// <summary>Suffix for an in-progress download; never loadable.</summary>
        public const string PartialExtension = ".partial";

        /// <summary>Sidecar recording a passed checksum so launches skip re-hashing.</summary>
        public const string MarkerExtension = ".ok";

        private readonly string _root;

        public WhisperModelStore() : this(DefaultRoot()) { }

        /// <param name="root">Application data root; tests pass a temp folder.</param>
        public WhisperModelStore(string root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }

        public static string DefaultRoot() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RadioRelay");

        public string ModelsDirectory => Path.Combine(_root, "models");

        /// <summary>
        /// Parent of the <c>runtimes\win-x64</c> folder the Whisper loader probes.
        /// </summary>
        public string NativeDirectory => Path.Combine(_root, "whisper");

        public string TranscriptsDirectory => Path.Combine(_root, "transcripts");

        public string ModelPath(WhisperModelTier tier) =>
            Path.Combine(ModelsDirectory, tier.FileName);

        public string PartialPath(WhisperModelTier tier) =>
            ModelPath(tier) + PartialExtension;

        public string MarkerPath(WhisperModelTier tier) =>
            ModelPath(tier) + MarkerExtension;

        /// <summary>
        /// True when the model is present at the right size and a marker vouches for
        /// its checksum. Deliberately cheap: hashing 466 MB on every launch would add
        /// seconds to startup for no benefit.
        /// </summary>
        public bool IsInstalled(WhisperModelTier tier)
        {
            var path = ModelPath(tier);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != tier.SizeBytes) return false;
            return MarkerMatches(tier, info);
        }

        /// <summary>
        /// Hashes the model and writes the marker on success. Returns false when the
        /// file is missing, the wrong size, or the digest does not match.
        /// </summary>
        public async Task<bool> VerifyAsync(WhisperModelTier tier, CancellationToken ct)
        {
            var path = ModelPath(tier);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != tier.SizeBytes) return false;

            var actual = await ComputeSha256Async(path, ct).ConfigureAwait(false);
            if (!string.Equals(actual, tier.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;

            WriteMarker(tier, info);
            return true;
        }

        public static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1 << 20, useAsync: true);
            using var sha = SHA256.Create();
            var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(ModelsDirectory);
            Directory.CreateDirectory(NativeDirectory);
        }

        /// <summary>
        /// Removes abandoned downloads for tiers that are already installed. A partial
        /// for a tier with no final file is kept so the next attempt can resume it.
        /// </summary>
        public void CleanupStalePartials() => CleanupStalePartials(WhisperModelCatalog.Tiers);

        /// <param name="tiers">Tiers to sweep; tests pass small synthetic ones.</param>
        internal void CleanupStalePartials(IReadOnlyList<WhisperModelTier> tiers)
        {
            if (!Directory.Exists(ModelsDirectory)) return;

            foreach (var tier in tiers)
            {
                var partial = PartialPath(tier);
                if (!File.Exists(partial) || !IsInstalled(tier)) continue;
                TryDelete(partial);
            }
        }

        /// <summary>Deletes a model and its marker, e.g. after a checksum mismatch.</summary>
        public void Remove(WhisperModelTier tier)
        {
            TryDelete(ModelPath(tier));
            TryDelete(MarkerPath(tier));
        }

        internal void WriteMarker(WhisperModelTier tier, FileInfo info)
        {
            try
            {
                Directory.CreateDirectory(ModelsDirectory);
                File.WriteAllText(
                    MarkerPath(tier),
                    string.Join(
                        '\n',
                        tier.Sha256,
                        info.Length.ToString(CultureInfo.InvariantCulture),
                        info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
            }
            catch (Exception ex)
            {
                // A missing marker only costs a re-hash next launch, so never fail here.
                ClientDiagnostics.Current?.LogException(
                    ErrorCodes.ClientTranscriptionModelFailure, "model marker write failed", ex);
            }
        }

        private bool MarkerMatches(WhisperModelTier tier, FileInfo info)
        {
            try
            {
                var markerPath = MarkerPath(tier);
                if (!File.Exists(markerPath)) return false;

                var lines = File.ReadAllLines(markerPath);
                if (lines.Length < 3) return false;

                return string.Equals(lines[0].Trim(), tier.Sha256, StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var length)
                    && length == info.Length
                    && long.TryParse(lines[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
                    && ticks == info.LastWriteTimeUtc.Ticks;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
