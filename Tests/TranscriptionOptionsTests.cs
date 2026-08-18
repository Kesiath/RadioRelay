using System;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class TranscriptionOptionsTests
{
    [Fact]
    public void Transcription_is_off_by_default()
    {
        var options = new TranscriptionOptions();

        Assert.False(options.Enabled);
        Assert.Equal(WhisperModelCatalog.DefaultId, options.Model);
        Assert.Equal("en", options.Language);
        Assert.Equal("", options.TranscriptsDirectory);
    }

    [Fact]
    public void Both_directions_are_transcribed_once_the_feature_is_on()
    {
        var options = new TranscriptionOptions();

        Assert.True(options.TranscribeReceive);
        Assert.True(options.TranscribeTransmit);
    }

    [Fact]
    public void Defaults_validate()
    {
        var validation = new TranscriptionOptions().Validate();

        Assert.True(validation.IsValid);
        Assert.Equal("", validation.Error);
        Assert.Equal(WhisperModelCatalog.DefaultId, validation.Tier.Id);
    }

    [Fact]
    public void A_thread_count_of_zero_resolves_to_a_game_friendly_default()
    {
        var validation = new TranscriptionOptions { Threads = 0 }.Validate();

        Assert.True(validation.IsValid);
        Assert.InRange(validation.Threads, 1, 4);
        Assert.Equal(TranscriptionOptions.DefaultThreadCount(), validation.Threads);
    }

    [Fact]
    public void The_default_thread_count_never_claims_the_whole_machine()
    {
        var threads = TranscriptionOptions.DefaultThreadCount();

        Assert.InRange(threads, 1, 4);
        Assert.True(threads <= Math.Max(1, Environment.ProcessorCount));
    }

    [Fact]
    public void An_explicit_thread_count_is_kept()
    {
        var validation = new TranscriptionOptions { Threads = 2 }.Validate();

        Assert.Equal(2, validation.Threads);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(TranscriptionOptions.MaxThreadLimit + 1)]
    public void An_impossible_thread_count_is_reported(int threads)
    {
        var validation = new TranscriptionOptions { Threads = threads }.Validate();

        Assert.False(validation.IsValid);
        Assert.Contains("thread", validation.Error);
    }

    [Fact]
    public void An_unknown_model_is_reported_rather_than_guessed()
    {
        var validation = new TranscriptionOptions { Model = "enormous.en" }.Validate();

        Assert.False(validation.IsValid);
        Assert.Contains("enormous.en", validation.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_language_is_reported(string language)
    {
        var validation = new TranscriptionOptions { Language = language }.Validate();

        Assert.False(validation.IsValid);
        Assert.Contains("language", validation.Error);
    }

    // Cosmetic values are clamped rather than rejected: a hand-edited settings file
    // should never stop the feature from starting.
    [Theory]
    [InlineData(0, TranscriptionOptions.MinLines)]
    [InlineData(99, TranscriptionOptions.MaxLinesLimit)]
    [InlineData(3, 3)]
    public void Line_counts_outside_the_supported_range_are_clamped(int requested, int expected)
    {
        var validation = new TranscriptionOptions { MaxLines = requested }.Validate();

        Assert.True(validation.IsValid);
        Assert.Equal(expected, validation.MaxLines);
    }

    [Theory]
    [InlineData(0d, TranscriptionOptions.MinHoldSeconds)]
    [InlineData(9999d, TranscriptionOptions.MaxHoldSeconds)]
    [InlineData(10d, 10d)]
    public void Hold_times_outside_the_supported_range_are_clamped(double requested, double expected)
    {
        var validation = new TranscriptionOptions { HoldSeconds = requested }.Validate();

        Assert.True(validation.IsValid);
        Assert.Equal(expected, validation.HoldSeconds);
    }

    [Fact]
    public void Cloning_leaves_the_original_untouched()
    {
        var options = new TranscriptionOptions { Enabled = true, MaxLines = 5 };

        var clone = options.Clone();
        clone.MaxLines = 8;
        clone.Enabled = false;

        Assert.Equal(5, options.MaxLines);
        Assert.True(options.Enabled);
        Assert.Equal(8, clone.MaxLines);
        Assert.False(clone.Enabled);
    }

    [Fact]
    public void Cloning_carries_every_property()
    {
        var options = new TranscriptionOptions
        {
            Enabled = true,
            Model = WhisperModelCatalog.SmallEnglishId,
            Language = "de",
            TranscribeReceive = false,
            TranscribeTransmit = false,
            Threads = 3,
            MaxLines = 7,
            HoldSeconds = 12d,
            TranscriptsDirectory = @"D:\logs"
        };

        var clone = options.Clone();

        Assert.True(clone.Enabled);
        Assert.Equal(WhisperModelCatalog.SmallEnglishId, clone.Model);
        Assert.Equal("de", clone.Language);
        Assert.False(clone.TranscribeReceive);
        Assert.False(clone.TranscribeTransmit);
        Assert.Equal(3, clone.Threads);
        Assert.Equal(7, clone.MaxLines);
        Assert.Equal(12d, clone.HoldSeconds);
        Assert.Equal(@"D:\logs", clone.TranscriptsDirectory);
    }
}
