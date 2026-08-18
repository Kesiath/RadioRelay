using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

/// <summary>
/// Stands in for Whisper so the whole pipeline can be exercised with no native
/// library and no model file. Mirrors the FakeRadioControlSurface pattern.
/// </summary>
public sealed class FakeSpeechRecognizer : ISpeechRecognizer
{
    private readonly Func<int, string> _textFor;
    private int _calls;

    public FakeSpeechRecognizer(Func<int, string>? textFor = null)
        => _textFor = textFor ?? (i => $"utterance {i}");

    public bool IsReady { get; set; } = true;

    /// <summary>Blocks each call until released, to exercise a slow engine.</summary>
    public ManualResetEventSlim? Gate { get; set; }

    /// <summary>Thrown from the next call, to exercise the worker's error handling.</summary>
    public Exception? ThrowOnTranscribe { get; set; }

    /// <summary>Reported no-speech probability, for hallucination-filter tests.</summary>
    public float NoSpeechProbability { get; set; }

    public int CallCount => Volatile.Read(ref _calls);

    /// <summary>Sample counts seen, in order, so callers can assert on audio length.</summary>
    public ConcurrentQueue<int> ReceivedSampleCounts { get; } = new();

    public bool Disposed { get; private set; }

    public async IAsyncEnumerable<RecognizedSegment> TranscribeAsync(
        ReadOnlyMemory<float> samples,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var index = Interlocked.Increment(ref _calls);
        ReceivedSampleCounts.Enqueue(samples.Length);

        Gate?.Wait(cancellationToken);
        if (ThrowOnTranscribe is { } ex)
        {
            ThrowOnTranscribe = null;
            throw ex;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await System.Threading.Tasks.Task.Yield();

        yield return new RecognizedSegment(
            _textFor(index),
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1),
            Probability: 0.9f,
            NoSpeechProbability: NoSpeechProbability);
    }

    public void Dispose() => Disposed = true;
}
