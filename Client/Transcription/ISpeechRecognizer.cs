using System;
using System.Collections.Generic;
using System.Threading;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// One recognised span of speech, decoupled from any engine's own result type so
    /// the rest of the pipeline can be tested without a native library present.
    /// </summary>
    /// <param name="Text">Recognised words, as returned by the engine.</param>
    /// <param name="Start">Offset from the start of the submitted audio.</param>
    /// <param name="End">End offset within the submitted audio.</param>
    /// <param name="Probability">Engine confidence, 0-1.</param>
    /// <param name="NoSpeechProbability">
    /// Engine's own estimate that this span is not speech. Whisper reports ~0.95 for
    /// silence while still emitting confident-looking text, so this is the primary
    /// signal for discarding hallucinations.
    /// </param>
    public readonly record struct RecognizedSegment(
        string Text,
        TimeSpan Start,
        TimeSpan End,
        float Probability,
        float NoSpeechProbability);

    /// <summary>
    /// Turns 16 kHz mono audio into text. The seam that keeps Whisper.net confined to
    /// a single implementation file.
    /// </summary>
    public interface ISpeechRecognizer : IDisposable
    {
        /// <summary>False once the engine has failed; the caller stops feeding it.</summary>
        bool IsReady { get; }

        /// <summary>
        /// Transcribes normalised samples in the range -1..1. Implementations may assume
        /// calls are serialised.
        /// </summary>
        IAsyncEnumerable<RecognizedSegment> TranscribeAsync(
            ReadOnlyMemory<float> samples, CancellationToken cancellationToken);
    }
}
