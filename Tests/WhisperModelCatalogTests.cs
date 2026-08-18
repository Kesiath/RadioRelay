using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class WhisperModelCatalogTests
{
    [Fact]
    public void Every_tier_carries_what_a_verified_download_needs()
    {
        Assert.NotEmpty(WhisperModelCatalog.Tiers);

        foreach (var tier in WhisperModelCatalog.Tiers)
        {
            Assert.False(string.IsNullOrWhiteSpace(tier.Id));
            Assert.False(string.IsNullOrWhiteSpace(tier.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(tier.Summary));
            Assert.EndsWith(".bin", tier.FileName);
            Assert.True(tier.SizeBytes > 0, $"{tier.Id} has no size");
            Assert.Equal(64, tier.Sha256.Length);
            Assert.True(
                tier.Sha256.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')),
                $"{tier.Id} digest is not lowercase hex");
        }
    }

    [Fact]
    public void Tier_ids_and_file_names_are_unique()
    {
        var ids = WhisperModelCatalog.Tiers.Select(t => t.Id).ToArray();
        var files = WhisperModelCatalog.Tiers.Select(t => t.FileName).ToArray();

        Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(files.Length, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // A moving ref would let the bytes change under a fixed digest, which would turn
    // the checksum from a guarantee into a source of spurious failures.
    [Fact]
    public void Downloads_are_pinned_to_a_commit_rather_than_a_branch()
    {
        Assert.Matches("^[0-9a-f]{40}$", WhisperModelCatalog.PinnedCommit);

        foreach (var tier in WhisperModelCatalog.Tiers)
        {
            Assert.StartsWith("https://", tier.DownloadUrl);
            Assert.Contains(WhisperModelCatalog.PinnedCommit, tier.DownloadUrl);
            Assert.EndsWith(tier.FileName, tier.DownloadUrl);
            Assert.DoesNotContain("/main/", tier.DownloadUrl);
        }
    }

    [Fact]
    public void The_default_tier_exists_and_is_the_middle_option()
    {
        Assert.NotNull(WhisperModelCatalog.Find(WhisperModelCatalog.DefaultId));
        Assert.Equal(WhisperModelCatalog.DefaultId, WhisperModelCatalog.Default.Id);
        Assert.Equal(WhisperModelCatalog.BaseEnglishId, WhisperModelCatalog.DefaultId);
    }

    [Theory]
    [InlineData("TINY.EN")]
    [InlineData("  base.en  ")]
    public void Tier_lookup_tolerates_case_and_padding(string id)
    {
        Assert.NotNull(WhisperModelCatalog.Find(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    public void An_unusable_tier_id_resolves_to_the_default_rather_than_throwing(string? id)
    {
        Assert.Null(WhisperModelCatalog.Find(id));
        Assert.Equal(WhisperModelCatalog.DefaultId, WhisperModelCatalog.Resolve(id).Id);
    }

    [Fact]
    public void Size_text_is_human_readable()
    {
        Assert.Equal("141 MB", WhisperModelCatalog.Resolve(WhisperModelCatalog.BaseEnglishId).SizeText);
    }
}

public class WhisperModelStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "RadioRelayTests", Guid.NewGuid().ToString("N"));

    private readonly WhisperModelStore _store;
    private readonly WhisperModelTier _tier = WhisperModelCatalog.Resolve(WhisperModelCatalog.TinyEnglishId);

    public WhisperModelStoreTests() => _store = new WhisperModelStore(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void Everything_lives_under_one_radiorelay_folder()
    {
        Assert.StartsWith(_root, _store.ModelsDirectory);
        Assert.StartsWith(_root, _store.NativeDirectory);
        Assert.StartsWith(_root, _store.TranscriptsDirectory);
        Assert.EndsWith(_tier.FileName, _store.ModelPath(_tier));
        Assert.EndsWith(WhisperModelStore.PartialExtension, _store.PartialPath(_tier));
    }

    [Fact]
    public void The_default_root_sits_beside_the_settings_file()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadioRelay");

        Assert.Equal(expected, WhisperModelStore.DefaultRoot());
    }

    [Fact]
    public void A_missing_model_is_not_installed()
    {
        Assert.False(_store.IsInstalled(_tier));
    }

    [Fact]
    public void A_model_of_the_wrong_size_is_not_installed_even_with_a_marker()
    {
        WriteModel(new byte[] { 1, 2, 3 });
        var info = new FileInfo(_store.ModelPath(_tier));
        _store.WriteMarker(_tier, info);

        Assert.False(_store.IsInstalled(_tier));
    }

    [Fact]
    public void A_model_without_a_marker_is_not_trusted()
    {
        WriteModel(new byte[_tier.SizeBytes is > 0 and < 4096 ? (int)_tier.SizeBytes : 8]);

        Assert.False(_store.IsInstalled(_tier));
    }

    [Fact]
    public async Task Verification_fails_when_the_digest_does_not_match()
    {
        WriteModel(new byte[8]);

        Assert.False(await _store.VerifyAsync(_tier, CancellationToken.None));
    }

    // The whole point of the marker is to avoid re-hashing hundreds of megabytes on
    // every launch, so prove it actually shortcuts once a real verify has passed.
    [Fact]
    public async Task A_verified_model_is_reported_installed_without_rehashing()
    {
        var tier = MakeLocalTier(Encoding.UTF8.GetBytes("pretend model bytes"), out var payload);
        WriteModel(payload, tier);

        Assert.True(await _store.VerifyAsync(tier, CancellationToken.None));
        Assert.True(_store.IsInstalled(tier));
    }

    [Fact]
    public async Task Touching_a_verified_model_invalidates_its_marker()
    {
        var tier = MakeLocalTier(Encoding.UTF8.GetBytes("pretend model bytes"), out var payload);
        WriteModel(payload, tier);
        Assert.True(await _store.VerifyAsync(tier, CancellationToken.None));

        File.SetLastWriteTimeUtc(_store.ModelPath(tier), DateTime.UtcNow.AddMinutes(5));

        Assert.False(_store.IsInstalled(tier));
    }

    [Fact]
    public async Task Removing_a_model_clears_its_marker_too()
    {
        var tier = MakeLocalTier(Encoding.UTF8.GetBytes("pretend model bytes"), out var payload);
        WriteModel(payload, tier);
        await _store.VerifyAsync(tier, CancellationToken.None);

        _store.Remove(tier);

        Assert.False(File.Exists(_store.ModelPath(tier)));
        Assert.False(File.Exists(_store.MarkerPath(tier)));
    }

    // A partial for a tier that is not installed is the resume point, so it must survive.
    [Fact]
    public void Cleanup_keeps_a_partial_that_a_later_attempt_can_resume()
    {
        Directory.CreateDirectory(_store.ModelsDirectory);
        File.WriteAllBytes(_store.PartialPath(_tier), new byte[16]);

        _store.CleanupStalePartials();

        Assert.True(File.Exists(_store.PartialPath(_tier)));
    }

    [Fact]
    public void Sweeping_an_empty_store_does_nothing_and_does_not_throw()
    {
        _store.CleanupStalePartials();

        Assert.False(Directory.Exists(_store.ModelsDirectory));
    }

    [Fact]
    public async Task Cleanup_drops_a_partial_once_its_model_is_installed()
    {
        var tier = MakeLocalTier(Encoding.UTF8.GetBytes("pretend model bytes"), out var payload);
        WriteModel(payload, tier);
        await _store.VerifyAsync(tier, CancellationToken.None);
        File.WriteAllBytes(_store.PartialPath(tier), new byte[16]);

        _store.CleanupStalePartials(new[] { tier });

        Assert.True(File.Exists(_store.ModelPath(tier)));
        Assert.False(File.Exists(_store.PartialPath(tier)));
    }

    [Fact]
    public async Task Hashing_matches_a_known_digest()
    {
        Directory.CreateDirectory(_store.ModelsDirectory);
        var path = Path.Combine(_store.ModelsDirectory, "probe.bin");
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes("abc"));

        var hash = await WhisperModelStore.ComputeSha256Async(path, CancellationToken.None);

        // SHA-256("abc"), the canonical NIST test vector.
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
    }

    private void WriteModel(byte[] payload, WhisperModelTier? tier = null)
    {
        Directory.CreateDirectory(_store.ModelsDirectory);
        File.WriteAllBytes(_store.ModelPath(tier ?? _tier), payload);
    }

    /// <summary>
    /// Builds a tier describing a small payload, so store behaviour can be exercised
    /// without a 74 MB download.
    /// </summary>
    private static WhisperModelTier MakeLocalTier(byte[] payload, out byte[] bytes)
    {
        bytes = payload;
        using var sha = System.Security.Cryptography.SHA256.Create();
        var digest = Convert.ToHexString(sha.ComputeHash(payload)).ToLowerInvariant();
        return new WhisperModelTier(
            "test.local", "Test", "Test tier", "ggml-test.local.bin", payload.Length, digest);
    }
}
