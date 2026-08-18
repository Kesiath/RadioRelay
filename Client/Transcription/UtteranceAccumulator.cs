using System;
using System.Buffers;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Accumulates one stream's PCM into whole utterances.
    /// <para>
    /// Pure buffering logic with no threading and no I/O, so the awkward cases — a
    /// transmission that starts and ends on the same tick, a five-minute PTT hold, a
    /// dead microphone — are all reachable from tests.
    /// </para>
    /// <para>
    /// Callers must serialise access; the audio engine already does, holding its state
    /// lock for the whole tick.
    /// </para>
    /// </summary>
    public sealed class UtteranceAccumulator
    {
        public const int SampleRate = 16_000;

        /// <summary>
        /// Whisper's native window is 30 s. Cutting at 25 leaves headroom and turns a
        /// very long transmission into a sequence of chunks instead of unbounded memory.
        /// </summary>
        public const double MaxUtteranceSeconds = 25d;

        /// <summary>
        /// Whisper reliably invents speech from sub-300 ms input, so squelch blips and
        /// accidental PTT taps are dropped before they ever reach it.
        /// </summary>
        public const double MinUtteranceSeconds = 0.35d;

        /// <summary>
        /// Below this RMS the stream is treated as silence. Catches a muted or dead
        /// microphone, which otherwise produces confident nonsense.
        /// </summary>
        public const double SilenceRmsThreshold = 0.0025d;

        public const int MaxSamples = (int)(MaxUtteranceSeconds * SampleRate);
        public const int MinSamples = (int)(MinUtteranceSeconds * SampleRate);

        private readonly VoiceStreamId _stream;
        private readonly Func<DateTime> _clock;

        private short[] _buffer = Array.Empty<short>();
        private int _count;
        private string _speaker = "";
        private long _sequence;
        private bool _continuation;
        private bool _active;

        public UtteranceAccumulator(VoiceStreamId stream, Func<DateTime>? clock = null)
        {
            _stream = stream;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public bool IsActive => _active;

        public int BufferedSamples => _count;

        public string Speaker => _speaker;

        /// <summary>Discards anything in flight and starts a fresh utterance.</summary>
        public void Start(string speaker)
        {
            Release();
            _speaker = speaker ?? "";
            _sequence = 0;
            _continuation = false;
            _active = true;
            _count = 0;
            _buffer = ArrayPool<short>.Shared.Rent(MaxSamples);
        }

        /// <summary>
        /// Appends a frame. Returns a job when the chunk cap is reached mid-transmission,
        /// so a long hold streams out instead of growing without limit.
        /// </summary>
        public UtteranceJob? Append(short[]? pcm, int count)
        {
            if (!_active || pcm == null || count <= 0) return null;

            var take = Math.Min(count, pcm.Length);
            UtteranceJob? flushed = null;

            int offset = 0;
            while (offset < take)
            {
                var room = MaxSamples - _count;
                if (room <= 0)
                {
                    // Cut here and carry on; dropping audio would silently lose speech.
                    flushed ??= BuildJob();
                    StartContinuation();
                    room = MaxSamples;
                }

                var chunk = Math.Min(room, take - offset);
                Buffer.BlockCopy(pcm, offset * sizeof(short), _buffer, _count * sizeof(short), chunk * sizeof(short));
                _count += chunk;
                offset += chunk;
            }

            return flushed;
        }

        /// <summary>
        /// Ends the utterance. Returns null when the audio was too short or too quiet
        /// to be worth transcribing.
        /// </summary>
        public UtteranceJob? End()
        {
            if (!_active) return null;

            var job = BufferIsWorthTranscribing() ? BuildJob() : null;
            if (job == null) Release();
            _active = false;
            _count = 0;
            _speaker = "";
            return job;
        }

        /// <summary>Abandons anything in flight, e.g. on shutdown or a stream reset.</summary>
        public void Reset()
        {
            Release();
            _active = false;
            _count = 0;
            _speaker = "";
            _sequence = 0;
            _continuation = false;
        }

        private bool BufferIsWorthTranscribing()
        {
            if (_count < MinSamples) return false;
            return Rms(_buffer, _count) >= SilenceRmsThreshold;
        }

        /// <summary>
        /// Hands the filled buffer to the job and rents a fresh one. A pointer swap
        /// rather than a copy, because this runs inside the audio lock.
        /// </summary>
        private UtteranceJob BuildJob()
        {
            var job = new UtteranceJob
            {
                Pcm = _buffer,
                SampleCount = _count,
                Source = _stream.Source,
                Channel = _stream.Channel,
                Speaker = _speaker,
                RemoteClientId = _stream.RemoteClientId,
                IsContinuation = _continuation,
                Sequence = _sequence,
                CapturedUtc = _clock()
            };

            _buffer = Array.Empty<short>();
            _count = 0;
            return job;
        }

        private void StartContinuation()
        {
            _sequence++;
            _continuation = true;
            _buffer = ArrayPool<short>.Shared.Rent(MaxSamples);
            _count = 0;
        }

        private void Release()
        {
            if (_buffer.Length > 0) ArrayPool<short>.Shared.Return(_buffer);
            _buffer = Array.Empty<short>();
        }

        public static double Rms(short[] samples, int count)
        {
            if (samples == null || count <= 0) return 0d;
            var take = Math.Min(count, samples.Length);
            if (take <= 0) return 0d;

            double sum = 0d;
            for (int i = 0; i < take; i++)
            {
                var value = samples[i] / 32768d;
                sum += value * value;
            }

            return Math.Sqrt(sum / take);
        }
    }
}
