using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Threading;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Hands utterances from the audio thread to the transcription worker.
    /// <para>
    /// Bounded and drop-oldest, matching the microphone capture queue in the audio
    /// engine. For subtitles the oldest item is the right thing to lose: it is already
    /// stale, and transcribing it would push it on screen behind newer lines.
    /// </para>
    /// </summary>
    public sealed class UtteranceQueue : IDisposable
    {
        public const int DefaultCapacity = 8;

        private readonly ConcurrentQueue<UtteranceJob> _queue = new();
        private readonly AutoResetEvent _signal = new(false);
        private readonly int _capacity;

        private int _count;
        private long _dropped;
        private bool _disposed;

        public UtteranceQueue(int capacity = DefaultCapacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
        }

        public int Count => Volatile.Read(ref _count);

        /// <summary>Total dropped since start, for the "…" marker and rate-limited logging.</summary>
        public long Dropped => Interlocked.Read(ref _dropped);

        public WaitHandle Signal => _signal;

        /// <summary>Never blocks; safe to call from the audio thread.</summary>
        public void Enqueue(UtteranceJob job)
        {
            if (job == null) return;

            // Count first, publish second. The other order leaves a window where a
            // consumer can dequeue and decrement before this increment lands, driving
            // the count negative and breaking the drop-oldest bound.
            Interlocked.Increment(ref _count);
            _queue.Enqueue(job);

            while (Volatile.Read(ref _count) > _capacity && _queue.TryDequeue(out var evicted))
            {
                Interlocked.Decrement(ref _count);
                Interlocked.Increment(ref _dropped);
                ReturnBuffer(evicted);
            }

            TrySignal();
        }

        public bool TryDequeue(out UtteranceJob job)
        {
            if (_queue.TryDequeue(out job!))
            {
                Interlocked.Decrement(ref _count);
                return true;
            }

            job = null!;
            return false;
        }

        /// <summary>Wakes a worker blocked on <see cref="Signal"/>, e.g. to stop it.</summary>
        public void Wake() => TrySignal();

        /// <summary>Drops everything queued and returns the pooled buffers.</summary>
        public void Clear()
        {
            while (_queue.TryDequeue(out var job))
            {
                Interlocked.Decrement(ref _count);
                ReturnBuffer(job);
            }
        }

        public static void ReturnBuffer(UtteranceJob? job)
        {
            if (job?.Pcm is { Length: > 0 } buffer) ArrayPool<short>.Shared.Return(buffer);
        }

        private void TrySignal()
        {
            // A racing Dispose is normal at shutdown and must not surface as an error.
            try { if (!_disposed) _signal.Set(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            _signal.Dispose();
        }
    }
}
