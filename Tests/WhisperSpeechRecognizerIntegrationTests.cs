using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

/// <summary>
/// Exercises the real Whisper engine. Opt-in: set RADIORELAY_WHISPER_MODEL to a ggml
/// model file to run these. Without it they pass trivially, so CI and everyday
/// `dotnet test` stay free of a multi-hundred-megabyte download.
/// </summary>
public class WhisperSpeechRecognizerIntegrationTests
{
    private const string ModelVariable = "RADIORELAY_WHISPER_MODEL";

    private static string? ModelPath
    {
        get
        {
            var path = Environment.GetEnvironmentVariable(ModelVariable);
            return string.IsNullOrWhiteSpace(path) || !File.Exists(path) ? null : path;
        }
    }

    private static string NativeDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayTests", "whisper-native");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static WhisperSpeechRecognizer Load(string modelPath) =>
        WhisperSpeechRecognizer.Load(
            modelPath,
            NativeDirectory(),
            new TranscriptionOptions { Threads = 2 }.Validate(),
            language: "en");

    // The embedded natives are the whole reason the published single-file exe works,
    // so their absence should fail loudly rather than at first use. This one runs
    // unconditionally: it needs no model.
    [Fact]
    public void The_native_libraries_are_embedded_and_can_be_laid_out_for_the_loader()
    {
        var directory = NativeDirectory();

        WhisperNativeRuntime.Prepare(directory);

        var laidOut = Path.Combine(directory, "runtimes", "win-x64");
        Assert.True(Directory.Exists(laidOut), $"{laidOut} was not created");
        Assert.True(File.Exists(Path.Combine(laidOut, "whisper.dll")), "whisper.dll was not extracted");
        Assert.NotEmpty(Directory.GetFiles(laidOut, "*.dll"));
    }

    [Fact]
    public void Preparing_the_runtime_twice_is_harmless()
    {
        WhisperNativeRuntime.Prepare(NativeDirectory());
        WhisperNativeRuntime.Prepare(NativeDirectory());
    }

    [Fact]
    public void A_blank_native_directory_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => WhisperNativeRuntime.Prepare("  "));
    }

    [Fact]
    public async Task A_model_loads_and_transcribes_speech()
    {
        if (ModelPath is not { } model) return;

        using var recognizer = Load(model);
        Assert.True(recognizer.IsReady);

        var segments = new List<RecognizedSegment>();
        await foreach (var segment in recognizer.TranscribeAsync(
            SpeechLikeAudio(seconds: 2), CancellationToken.None))
        {
            segments.Add(segment);
        }

        // Synthetic audio is not real speech, so assert the engine ran and reported
        // usable metadata rather than asserting on specific words.
        Assert.All(segments, s => Assert.InRange(s.NoSpeechProbability, 0f, 1f));
    }

    // The behaviour the whole filter design rests on: Whisper returns confident-looking
    // text for silence, flagged only by NoSpeechProbability.
    [Fact]
    public async Task Silence_is_reported_as_non_speech_and_the_filter_drops_it()
    {
        if (ModelPath is not { } model) return;

        using var recognizer = Load(model);

        var segments = new List<RecognizedSegment>();
        await foreach (var segment in recognizer.TranscribeAsync(
            new float[16_000 * 3], CancellationToken.None))
        {
            segments.Add(segment);
        }

        Assert.NotEmpty(segments);
        Assert.True(
            segments.All(s => s.NoSpeechProbability > TranscriptTextFilter.NoSpeechCutoff),
            "silence was not flagged as non-speech: " +
            string.Join(", ", segments.Select(s => $"'{s.Text.Trim()}' ns={s.NoSpeechProbability:F2}")));

        Assert.Equal("", TranscriptTextFilter.Join(segments));
    }

    [Fact]
    public async Task Empty_audio_produces_nothing_without_calling_the_engine()
    {
        if (ModelPath is not { } model) return;

        using var recognizer = Load(model);

        var count = 0;
        await foreach (var _ in recognizer.TranscribeAsync(ReadOnlyMemory<float>.Empty, CancellationToken.None))
            count++;

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task A_disposed_recognizer_stops_accepting_work()
    {
        if (ModelPath is not { } model) return;

        var recognizer = Load(model);
        recognizer.Dispose();
        recognizer.Dispose();

        Assert.False(recognizer.IsReady);

        var count = 0;
        await foreach (var _ in recognizer.TranscribeAsync(SpeechLikeAudio(1), CancellationToken.None))
            count++;

        Assert.Equal(0, count);
    }

    [Fact]
    public void A_missing_model_file_fails_at_load_rather_than_at_first_use()
    {
        if (ModelPath is null) return;

        var missing = Path.Combine(Path.GetTempPath(), $"no-such-model-{Guid.NewGuid():N}.bin");

        Assert.ThrowsAny<Exception>(() => Load(missing));
    }

    /// <summary>A tone sweep: not speech, but enough signal to exercise a real decode.</summary>
    private static float[] SpeechLikeAudio(int seconds)
    {
        var samples = new float[16_000 * seconds];
        for (int i = 0; i < samples.Length; i++)
        {
            var t = i / 16_000d;
            var frequency = 180 + 120 * Math.Sin(2 * Math.PI * 3 * t);
            samples[i] = (float)(0.25 * Math.Sin(2 * Math.PI * frequency * t));
        }

        return samples;
    }
}
