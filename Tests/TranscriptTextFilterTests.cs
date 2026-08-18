using System;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class TranscriptTextFilterTests
{
    private static RecognizedSegment Segment(string text, float noSpeech = 0f) =>
        new(text, TimeSpan.Zero, TimeSpan.FromSeconds(1), 0.9f, noSpeech);

    // Whisper's stock output for silence, measured at NoSpeechProbability 0.95.
    [Theory]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData("[ Silence ]")]
    [InlineData("(upbeat music)")]
    [InlineData("♪♪♪")]
    [InlineData("Thank you.")]
    [InlineData("thank you")]
    [InlineData("Thanks for watching!")]
    [InlineData("you")]
    [InlineData("You.")]
    [InlineData("Bye.")]
    [InlineData("Subtitles by the Amara.org community")]
    [InlineData("   ")]
    [InlineData("")]
    [InlineData(null)]
    public void Known_hallucinations_are_dropped(string? text)
    {
        Assert.Equal("", TranscriptTextFilter.Clean(text));
    }

    // Far more important than catching artefacts: never eat a real radio call.
    [Theory]
    [InlineData("Roger.")]
    [InlineData("Copy.")]
    [InlineData("Wilco.")]
    [InlineData("Negative.")]
    [InlineData("Contact left.")]
    [InlineData("Say again.")]
    [InlineData("Bingo fuel.")]
    [InlineData("Fox two.")]
    [InlineData("Two.")]
    [InlineData("Cleared hot.")]
    [InlineData("Thank you for the vector, tower.")]
    [InlineData("Bye for now, switching to tower.")]
    public void Real_radio_calls_survive(string text)
    {
        Assert.Equal(text, TranscriptTextFilter.Clean(text));
    }

    [Fact]
    public void Annotations_are_stripped_from_otherwise_real_speech()
    {
        Assert.Equal(
            "Contact, two bandits.",
            TranscriptTextFilter.Clean("[BLANK_AUDIO] Contact, two bandits."));
    }

    [Fact]
    public void Collapsed_whitespace_keeps_lines_tidy()
    {
        Assert.Equal("Copy that", TranscriptTextFilter.Clean("  Copy\n\n  that  "));
    }

    // Whisper stutter-loops on noise.
    [Fact]
    public void A_looped_single_word_is_dropped()
    {
        Assert.Equal("", TranscriptTextFilter.Clean("you you you you you you"));
    }

    [Fact]
    public void A_genuine_short_repeat_survives()
    {
        Assert.Equal("Say again, say again.", TranscriptTextFilter.Clean("Say again, say again."));
    }

    [Fact]
    public void A_segment_the_engine_calls_non_speech_is_dropped_regardless_of_text()
    {
        Assert.True(TranscriptTextFilter.ShouldDrop(Segment("Contact, two bandits.", noSpeech: 0.95f)));
    }

    [Fact]
    public void A_confident_segment_is_kept()
    {
        Assert.False(TranscriptTextFilter.ShouldDrop(Segment("Contact, two bandits.", noSpeech: 0.05f)));
    }

    [Fact]
    public void Joining_concatenates_the_surviving_segments()
    {
        var text = TranscriptTextFilter.Join(new[]
        {
            Segment("Contact, two bandits,"),
            Segment("[BLANK_AUDIO]"),
            Segment("bullseye 270 for 40.")
        });

        Assert.Equal("Contact, two bandits, bullseye 270 for 40.", text);
    }

    [Fact]
    public void Joining_nothing_usable_yields_an_empty_line()
    {
        Assert.Equal("", TranscriptTextFilter.Join(new[] { Segment("[BLANK_AUDIO]"), Segment("you") }));
        Assert.Equal("", TranscriptTextFilter.Join(Array.Empty<RecognizedSegment>()));
        Assert.Equal("", TranscriptTextFilter.Join(null!));
    }

    [Fact]
    public void Normalising_strips_case_and_punctuation()
    {
        Assert.Equal("thank you", TranscriptTextFilter.Normalise("  Thank   you!!  "));
    }
}
