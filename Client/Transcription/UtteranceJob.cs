using System;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// One chunk of speech waiting to be transcribed.
    /// <para>
    /// <see cref="Pcm"/> is rented from <see cref="System.Buffers.ArrayPool{T}"/> and is
    /// longer than <see cref="SampleCount"/>; only the first <see cref="SampleCount"/>
    /// samples are real. Whoever finishes with the job returns the array to the pool.
    /// </para>
    /// </summary>
    public sealed class UtteranceJob
    {
        public required short[] Pcm { get; init; }
        public required int SampleCount { get; init; }
        public required TranscriptSource Source { get; init; }

        /// <summary>Null for local transmissions; see <see cref="VoiceStreamId"/>.</summary>
        public RadioChannel? Channel { get; init; }

        public string Speaker { get; init; } = "";
        public string RemoteClientId { get; init; } = "";

        /// <summary>
        /// True when a long transmission was cut at
        /// <see cref="UtteranceAccumulator.MaxUtteranceSeconds"/> and this chunk carries on
        /// from the previous one.
        /// </summary>
        public bool IsContinuation { get; init; }

        /// <summary>Monotonic within a stream, so chunks render in the order spoken.</summary>
        public long Sequence { get; init; }

        public DateTime CapturedUtc { get; init; }

        /// <summary>
        /// Transcript line this job fills in. Assigned by <see cref="TranscriptionService"/>
        /// when the pending line is raised, so the finished text can replace it in place.
        /// </summary>
        public long LineId { get; set; }

        public double DurationSeconds => SampleCount / (double)UtteranceAccumulator.SampleRate;
    }
}
