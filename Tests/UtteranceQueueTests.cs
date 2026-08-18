using System;
using System.Linq;
using System.Threading.Tasks;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class UtteranceQueueTests
{
    private static UtteranceJob Job(long id) => new()
    {
        Pcm = new short[16],
        SampleCount = 16,
        Source = TranscriptSource.RemoteRx,
        Speaker = $"SPEAKER {id}",
        Sequence = id,
        LineId = id
    };

    [Fact]
    public void An_empty_queue_yields_nothing()
    {
        using var queue = new UtteranceQueue();

        Assert.Equal(0, queue.Count);
        Assert.False(queue.TryDequeue(out _));
    }

    [Fact]
    public void Items_come_back_in_the_order_they_went_in()
    {
        using var queue = new UtteranceQueue(capacity: 4);
        for (int i = 1; i <= 3; i++) queue.Enqueue(Job(i));

        Assert.Equal(3, queue.Count);
        for (int i = 1; i <= 3; i++)
        {
            Assert.True(queue.TryDequeue(out var job));
            Assert.Equal(i, job.LineId);
        }
    }

    // Stale subtitles are worthless, and transcribing them would push them on screen
    // behind newer lines, so overflow drops the oldest rather than the newest.
    [Fact]
    public void Overflow_drops_the_oldest_item()
    {
        using var queue = new UtteranceQueue(capacity: 2);
        queue.Enqueue(Job(1));
        queue.Enqueue(Job(2));
        queue.Enqueue(Job(3));

        Assert.Equal(2, queue.Count);
        Assert.Equal(1, queue.Dropped);

        Assert.True(queue.TryDequeue(out var first));
        Assert.Equal(2, first.LineId);
        Assert.True(queue.TryDequeue(out var second));
        Assert.Equal(3, second.LineId);
    }

    [Fact]
    public void Nothing_is_dropped_while_the_queue_is_within_capacity()
    {
        using var queue = new UtteranceQueue(capacity: 8);
        for (int i = 0; i < 8; i++) queue.Enqueue(Job(i));

        Assert.Equal(0, queue.Dropped);
        Assert.Equal(8, queue.Count);
    }

    [Fact]
    public void A_null_job_is_ignored()
    {
        using var queue = new UtteranceQueue();

        queue.Enqueue(null!);

        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Enqueuing_signals_a_waiting_worker()
    {
        using var queue = new UtteranceQueue();

        queue.Enqueue(Job(1));

        Assert.True(queue.Signal.WaitOne(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Waking_signals_without_queuing_anything()
    {
        using var queue = new UtteranceQueue();

        queue.Wake();

        Assert.True(queue.Signal.WaitOne(TimeSpan.FromSeconds(2)));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Clearing_empties_the_queue()
    {
        using var queue = new UtteranceQueue(capacity: 8);
        for (int i = 0; i < 5; i++) queue.Enqueue(Job(i));

        queue.Clear();

        Assert.Equal(0, queue.Count);
        Assert.False(queue.TryDequeue(out _));
    }

    // Three radios can receive at once while the worker drains, so the queue is
    // genuinely contended. It must never report a negative depth and must settle back
    // within capacity once the producers stop.
    [Fact]
    public void The_count_never_goes_negative_under_concurrent_use()
    {
        using var queue = new UtteranceQueue(capacity: 4);

        var producers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 500; i++) queue.Enqueue(Job(i));
        })).ToArray();

        var consumer = Task.Run(() =>
        {
            for (int i = 0; i < 4000; i++)
            {
                queue.TryDequeue(out _);
                Assert.True(queue.Count >= 0, "queue depth went negative");
            }
        });

        Task.WaitAll(producers.Append(consumer).ToArray());

        Assert.True(queue.Count >= 0);
        Assert.True(queue.Count <= 4, $"queue settled above capacity at {queue.Count}");
    }

    [Fact]
    public void Disposing_twice_is_safe()
    {
        var queue = new UtteranceQueue();
        queue.Enqueue(Job(1));

        queue.Dispose();
        queue.Dispose();
    }

    // Shutdown races an in-flight enqueue; that must not surface as an error.
    [Fact]
    public void Enqueuing_after_disposal_does_not_throw()
    {
        var queue = new UtteranceQueue();
        queue.Dispose();

        queue.Enqueue(Job(1));
        queue.Wake();
    }

    [Fact]
    public void Returning_a_buffer_tolerates_a_null_job_and_an_empty_array()
    {
        UtteranceQueue.ReturnBuffer(null);
        UtteranceQueue.ReturnBuffer(new UtteranceJob
        {
            Pcm = Array.Empty<short>(),
            SampleCount = 0,
            Source = TranscriptSource.LocalTx
        });
    }

    [Fact]
    public void A_capacity_below_one_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UtteranceQueue(0));
    }
}
