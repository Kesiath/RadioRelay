using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Shared.Diagnostics;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Turns radio traffic into transcript lines.
    /// <para>
    /// Implements <see cref="IVoiceTap"/>, so the audio engine only ever does a copy and
    /// an O(1) enqueue while holding its state lock. All recognition happens on one
    /// background worker, because the app runs alongside a game and audio must always win.
    /// </para>
    /// <para>
    /// Recognition is strictly serialised: Whisper is already internally multi-threaded,
    /// so running three utterances at once would only thrash the CPU. Serialising also
    /// keeps lines in the order they were spoken.
    /// </para>
    /// </summary>
    public sealed class TranscriptionService : IVoiceTap, IDisposable
    {
        /// <summary>Neutral colour for own transmissions, which belong to no one radio.</summary>
        public static readonly Color LocalTransmitColor = Color.FromArgb(200, 200, 200);

        private readonly ISpeechRecognizer _recognizer;
        private readonly TranscriptionOptions _options;
        private readonly Func<DateTime> _clock;

        private readonly Dictionary<VoiceStreamId, UtteranceAccumulator> _accumulators = new();
        private readonly object _accumulatorLock = new();

        private readonly UtteranceQueue _queue;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Thread _worker;

        private long _nextLineId;
        private volatile bool _stopping;
        private bool _disposed;

        /// <summary>
        /// Raised when a line is created (pending, no text yet) and again once its text
        /// arrives under the same <see cref="TranscriptLine.Id"/>.
        /// <para>
        /// Fires on the worker thread for finished text and on the audio thread for the
        /// pending line. Subscribers marshal for themselves; the overlay already does,
        /// which keeps this one hop rather than two.
        /// </para>
        /// </summary>
        public event Action<TranscriptLine>? TranscriptReady;

        public TranscriptionService(
            ISpeechRecognizer recognizer,
            TranscriptionOptions options,
            Func<DateTime>? clock = null,
            int queueCapacity = UtteranceQueue.DefaultCapacity)
        {
            _recognizer = recognizer ?? throw new ArgumentNullException(nameof(recognizer));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Clone();
            _clock = clock ?? (() => DateTime.UtcNow);
            _queue = new UtteranceQueue(queueCapacity);

            // A dedicated thread rather than a long-running Task: the loop blocks on the
            // async work, so thread priority stays scoped to this thread instead of
            // leaking onto a pool thread via an await continuation.
            _worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "RadioRelay transcription",
                Priority = ThreadPriority.BelowNormal
            };
            _worker.Start();
        }

        /// <summary>Utterances discarded because recognition fell behind.</summary>
        public long DroppedUtterances => _queue.Dropped;

        public int PendingUtterances => _queue.Count;

        // --- IVoiceTap: called from the audio timer thread, inside the engine lock ---

        public void OnUtteranceStart(VoiceStreamId stream, string speaker)
        {
            if (_stopping || !WantsSource(stream.Source)) return;

            lock (_accumulatorLock)
            {
                if (!_accumulators.TryGetValue(stream, out var accumulator))
                {
                    accumulator = new UtteranceAccumulator(stream, _clock);
                    _accumulators[stream] = accumulator;
                }

                accumulator.Start(speaker);
            }
        }

        public void OnFrame(VoiceStreamId stream, short[] pcm, int count)
        {
            if (_stopping || pcm == null || count <= 0) return;

            UtteranceJob? flushed;
            lock (_accumulatorLock)
            {
                if (!_accumulators.TryGetValue(stream, out var accumulator)) return;
                flushed = accumulator.Append(pcm, count);
            }

            // A long PTT hold reached the chunk cap; ship it and keep accumulating.
            if (flushed != null) Publish(flushed);
        }

        public void OnUtteranceEnd(VoiceStreamId stream)
        {
            if (_stopping) return;

            UtteranceJob? job;
            lock (_accumulatorLock)
            {
                if (!_accumulators.TryGetValue(stream, out var accumulator)) return;
                job = accumulator.End();
            }

            if (job != null) Publish(job);
        }

        private bool WantsSource(TranscriptSource source) => source switch
        {
            TranscriptSource.RemoteRx => _options.TranscribeReceive,
            TranscriptSource.LocalTx => _options.TranscribeTransmit,
            _ => false
        };

        /// <summary>
        /// Raises the pending line and queues the audio. Raising here is what puts the
        /// speaker on screen immediately, ahead of the words.
        /// </summary>
        private void Publish(UtteranceJob job)
        {
            job.LineId = Interlocked.Increment(ref _nextLineId);
            RaiseTranscript(BuildLine(job, text: "", pending: true));
            _queue.Enqueue(job);
        }

        private TranscriptLine BuildLine(UtteranceJob job, string text, bool pending) => new()
        {
            Id = job.LineId,
            Speaker = string.IsNullOrWhiteSpace(job.Speaker) ? "UNKNOWN" : job.Speaker,
            Source = job.Source,
            Channel = job.Channel,
            Color = job.Channel?.HudColor ?? LocalTransmitColor,
            Text = text,
            IsPending = pending,
            CreatedUtc = job.CapturedUtc
        };

        // --- worker ---

        private void WorkerLoop()
        {
            while (!_stopping)
            {
                try { _queue.Signal.WaitOne(); }
                catch (ObjectDisposedException) { return; }

                while (!_stopping && _queue.TryDequeue(out var job))
                {
                    try
                    {
                        TranscribeAsync(job).GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        // Shutdown; nothing to report.
                    }
                    catch (Exception ex)
                    {
                        ClientDiagnostics.Current?.LogException(
                            ErrorCodes.ClientTranscriptionFailure, "transcription job failed", ex);
                    }
                    finally
                    {
                        UtteranceQueue.ReturnBuffer(job);
                    }
                }
            }
        }

        private async Task TranscribeAsync(UtteranceJob job)
        {
            if (!_recognizer.IsReady || job.SampleCount <= 0) return;

            var floats = ArrayPool<float>.Shared.Rent(job.SampleCount);
            try
            {
                // Decode-side convention, matching RadioReceiveFrameProcessor.
                for (int i = 0; i < job.SampleCount; i++) floats[i] = job.Pcm[i] / 32768f;

                var segments = new List<RecognizedSegment>();
                await foreach (var segment in _recognizer
                    .TranscribeAsync(floats.AsMemory(0, job.SampleCount), _cancellation.Token)
                    .ConfigureAwait(false))
                {
                    segments.Add(segment);
                }

                var text = TranscriptTextFilter.Join(segments);
                if (text.Length == 0) return;

                RaiseTranscript(BuildLine(job, text, pending: false));
            }
            finally
            {
                ArrayPool<float>.Shared.Return(floats);
            }
        }

        private void RaiseTranscript(TranscriptLine line)
        {
            var handlers = TranscriptReady;
            if (handlers == null) return;

            // Invoked one at a time rather than through the multicast delegate: a single
            // throwing subscriber would otherwise stop every later one, so a disposed
            // overlay could silently starve the comms recorder.
            foreach (var handler in handlers.GetInvocationList())
            {
                try { ((Action<TranscriptLine>)handler)(line); }
                catch (Exception ex)
                {
                    ClientDiagnostics.Current?.LogException(
                        ErrorCodes.ClientTranscriptionFailure, "transcript subscriber failed", ex);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _stopping = true;
            _cancellation.Cancel();
            _queue.Wake();

            // Whisper only checks for abort between decode steps, so a long job can
            // outlive this wait. The process is either exiting or the user just turned
            // the feature off; either way, blocking the UI would be worse than letting
            // the thread finish on its own.
            _worker.Join(TimeSpan.FromSeconds(2));

            lock (_accumulatorLock)
            {
                foreach (var accumulator in _accumulators.Values) accumulator.Reset();
                _accumulators.Clear();
            }

            _queue.Dispose();
            _cancellation.Dispose();
            _recognizer.Dispose();
        }
    }
}
