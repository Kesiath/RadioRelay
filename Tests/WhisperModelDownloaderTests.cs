using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class WhisperModelDownloaderTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "RadioRelayTests", Guid.NewGuid().ToString("N"));

    private readonly WhisperModelStore _store;
    private readonly byte[] _payload;
    private readonly WhisperModelTier _tier;

    public WhisperModelDownloaderTests()
    {
        _store = new WhisperModelStore(_root);
        _payload = Encoding.UTF8.GetBytes(new string('m', 4096));
        using var sha = SHA256.Create();
        _tier = new WhisperModelTier(
            "test.local",
            "Test",
            "Test tier",
            "ggml-test.local.bin",
            _payload.Length,
            Convert.ToHexString(sha.ComputeHash(_payload)).ToLowerInvariant());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>
    /// Serves the payload over loopback so resume, cancellation and corruption are
    /// exercised against a real HTTP stack rather than a mocked stream.
    /// </summary>
    private sealed class PayloadServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly byte[] _payload;
        private readonly CancellationTokenSource _stop = new();

        public PayloadServer(byte[] payload)
        {
            _payload = payload;
            Prefix = $"http://127.0.0.1:{FreePort()}/";
            _listener.Prefixes.Add(Prefix);
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        public string Prefix { get; }

        /// <summary>Serves altered bytes, to exercise the checksum path.</summary>
        public bool Corrupt { get; set; }

        /// <summary>Answers 200 with the whole file even when a range was requested.</summary>
        public bool IgnoreRange { get; set; }

        private int _requestCount;
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <summary>Range start of the last request; -1 when none was sent.</summary>
        public long LastRangeStart = -1;

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception) { return; }

                Interlocked.Increment(ref _requestCount);
                var body = Corrupt ? Corrupted(_payload) : _payload;
                var start = 0L;

                var rangeHeader = context.Request.Headers["Range"];
                if (!IgnoreRange && rangeHeader is { Length: > 0 } &&
                    rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(rangeHeader[6..].TrimEnd('-'), out var parsed))
                {
                    start = Math.Clamp(parsed, 0, body.Length);
                    Interlocked.Exchange(ref LastRangeStart, start);
                    context.Response.StatusCode = (int)HttpStatusCode.PartialContent;
                }
                else
                {
                    context.Response.StatusCode = (int)HttpStatusCode.OK;
                }

                context.Response.ContentLength64 = body.Length - start;
                try
                {
                    await context.Response.OutputStream.WriteAsync(body.AsMemory((int)start));
                    context.Response.OutputStream.Close();
                }
                catch (Exception) { }
            }
        }

        private static byte[] Corrupted(byte[] source)
        {
            var copy = (byte[])source.Clone();
            copy[0] ^= 0xFF;
            return copy;
        }

        private static int FreePort()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _listener.Stop(); } catch (Exception) { }
            try { _listener.Close(); } catch (Exception) { }
        }
    }

    private WhisperModelDownloader DownloaderFor(PayloadServer server) =>
        new(_store,
            () => new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            tier => server.Prefix + tier.FileName);

    [Fact]
    public async Task A_model_downloads_and_verifies()
    {
        using var server = new PayloadServer(_payload);

        var result = await DownloaderFor(server).DownloadAsync(_tier, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.True(_store.IsInstalled(_tier));
        Assert.Equal(_payload, await File.ReadAllBytesAsync(_store.ModelPath(_tier)));
        // The partial must not survive a successful download.
        Assert.False(File.Exists(_store.PartialPath(_tier)));
    }

    [Fact]
    public async Task Progress_is_reported_through_to_verification()
    {
        using var server = new PayloadServer(_payload);
        var reports = new ConcurrentQueue<ModelDownloadProgress>();

        var result = await DownloaderFor(server).DownloadAsync(
            _tier, new Progress<ModelDownloadProgress>(reports.Enqueue), CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.NotEmpty(reports);
        Assert.Contains(reports, r => r.Stage == "Verifying");
    }

    [Fact]
    public async Task An_already_installed_model_is_not_fetched_again()
    {
        using var server = new PayloadServer(_payload);
        var downloader = DownloaderFor(server);
        await downloader.DownloadAsync(_tier, null, CancellationToken.None);
        var before = server.RequestCount;

        var result = await downloader.DownloadAsync(_tier, null, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(before, server.RequestCount);
    }

    [Fact]
    public async Task A_partial_download_is_resumed_rather_than_restarted()
    {
        using var server = new PayloadServer(_payload);
        _store.EnsureDirectories();
        await File.WriteAllBytesAsync(_store.PartialPath(_tier), _payload[..1024]);

        var result = await DownloaderFor(server).DownloadAsync(_tier, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1024, Interlocked.Read(ref server.LastRangeStart));
        Assert.Equal(_payload, await File.ReadAllBytesAsync(_store.ModelPath(_tier)));
    }

    // Some mirrors answer 200 to a ranged request; appending would corrupt the file.
    [Fact]
    public async Task A_server_that_ignores_the_range_restarts_the_download_cleanly()
    {
        using var server = new PayloadServer(_payload) { IgnoreRange = true };
        _store.EnsureDirectories();
        await File.WriteAllBytesAsync(_store.PartialPath(_tier), _payload[..1024]);

        var result = await DownloaderFor(server).DownloadAsync(_tier, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(_payload, await File.ReadAllBytesAsync(_store.ModelPath(_tier)));
    }

    // Never hand an unverified blob to a native library.
    [Fact]
    public async Task A_corrupt_download_is_rejected_and_leaves_nothing_loadable()
    {
        using var server = new PayloadServer(_payload) { Corrupt = true };

        var result = await DownloaderFor(server).DownloadAsync(_tier, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("checksum", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(_store.ModelPath(_tier)));
        Assert.False(File.Exists(_store.PartialPath(_tier)));
        Assert.False(_store.IsInstalled(_tier));
    }

    // A crash between the move and the marker write leaves a good file with no marker.
    [Fact]
    public async Task An_unverified_but_complete_file_is_verified_instead_of_refetched()
    {
        using var server = new PayloadServer(_payload);
        _store.EnsureDirectories();
        await File.WriteAllBytesAsync(_store.ModelPath(_tier), _payload);

        var result = await DownloaderFor(server).DownloadAsync(_tier, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(0, server.RequestCount);
        Assert.True(_store.IsInstalled(_tier));
    }

    [Fact]
    public async Task A_complete_but_wrong_file_is_discarded_and_refetched()
    {
        using var server = new PayloadServer(_payload);
        _store.EnsureDirectories();
        await File.WriteAllBytesAsync(_store.ModelPath(_tier), new byte[_payload.Length]);

        var result = await DownloaderFor(server).DownloadAsync(_tier, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, server.RequestCount);
        Assert.Equal(_payload, await File.ReadAllBytesAsync(_store.ModelPath(_tier)));
    }

    [Fact]
    public async Task An_unreachable_server_is_reported_rather_than_thrown()
    {
        var downloader = new WhisperModelDownloader(
            _store,
            () => new HttpClient { Timeout = TimeSpan.FromSeconds(5) },
            _ => "http://127.0.0.1:1/missing.bin");

        var result = await downloader.DownloadAsync(_tier, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.NotEqual("", result.Error);
    }

    [Fact]
    public async Task A_missing_file_on_the_server_is_reported()
    {
        using var server = new PayloadServer(_payload);
        var downloader = new WhisperModelDownloader(
            _store,
            () => new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
            _ => "http://127.0.0.1:1/nope.bin");

        var result = await downloader.DownloadAsync(_tier, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(_store.IsInstalled(_tier));
    }

    // Cancellation must surface as cancellation so the dialog can say "resume later"
    // rather than reporting a failure and discarding progress.
    [Fact]
    public async Task Cancelling_surfaces_as_cancellation_rather_than_a_failure_result()
    {
        using var server = new PayloadServer(_payload);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => DownloaderFor(server).DownloadAsync(_tier, null, cancellation.Token));
    }

    [Fact]
    public async Task A_null_store_or_tier_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new WhisperModelDownloader(null!));

        var downloader = new WhisperModelDownloader(_store);
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => downloader.DownloadAsync(null!, null, CancellationToken.None));
    }

    [Fact]
    public void A_drive_with_room_passes_the_space_check()
    {
        Assert.True(WhisperModelDownloader.TryCheckFreeSpace(_root, 1024, out var error));
        Assert.Equal("", error);
    }

    [Fact]
    public void An_impossible_space_requirement_is_reported()
    {
        var ok = WhisperModelDownloader.TryCheckFreeSpace(_root, long.MaxValue / 2, out var error);

        Assert.False(ok);
        Assert.Contains("free space", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, 100, 0)]
    [InlineData(50, 100, 50)]
    [InlineData(100, 100, 100)]
    [InlineData(150, 100, 100)]
    [InlineData(10, 0, 0)]
    public void Progress_percentages_are_clamped_to_a_sane_range(long received, long total, int expected)
    {
        Assert.Equal(expected, new ModelDownloadProgress(received, total, "Downloading").Percent);
    }

    [Fact]
    public void Progress_reads_as_a_size_and_a_percentage()
    {
        var text = new ModelDownloadProgress(50 * 1024 * 1024, 100 * 1024 * 1024, "Downloading").Describe();

        Assert.Contains("Downloading", text);
        Assert.Contains("50 / 100 MB", text);
        Assert.Contains("50%", text);
    }
}
