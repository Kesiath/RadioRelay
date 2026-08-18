using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class TranscriptionServiceTests
{
    private static readonly RadioChannel Radio1 = new()
    {
        Name = "RADIO 1",
        Frequency = 251.000f,
        HudColor = System.Drawing.Color.FromArgb(90, 160, 235)
    };

    private static readonly RadioChannel Radio2 = new()
    {
        Name = "RADIO 2",
        Frequency = 305.000f,
        HudColor = System.Drawing.Color.FromArgb(235, 160, 90)
    };

    private static VoiceStreamId Rx(RadioChannel radio, string client = "alpha") =>
        new(TranscriptSource.RemoteRx, radio, client);

    private static readonly VoiceStreamId Tx =
        new(TranscriptSource.LocalTx, null, "");

    private static short[] Speech(double seconds, short amplitude = 8000)
    {
        var pcm = new short[(int)(seconds * UtteranceAccumulator.SampleRate)];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(i % 2 == 0 ? amplitude : -amplitude);
        return pcm;
    }

    /// <summary>Collects transcript lines and lets a test wait for finished ones.</summary>
    private sealed class Sink
    {
        private readonly CountdownEvent _finished;
        public ConcurrentQueue<TranscriptLine> Lines { get; } = new();

        public Sink(int expectedFinished) => _finished = new CountdownEvent(expectedFinished);

        public void Handle(TranscriptLine line)
        {
            Lines.Enqueue(line);
            if (!line.IsPending && !_finished.IsSet) _finished.Signal();
        }

        public bool WaitForFinished(int seconds = 10) =>
            _finished.Wait(TimeSpan.FromSeconds(seconds));

        public IReadOnlyList<TranscriptLine> Finished =>
            Lines.Where(l => !l.IsPending).ToList();

        public IReadOnlyList<TranscriptLine> Pending =>
            Lines.Where(l => l.IsPending).ToList();
    }

    private static void Transmit(
        TranscriptionService service, VoiceStreamId stream, string speaker, double seconds = 1d)
    {
        var pcm = Speech(seconds);
        service.OnUtteranceStart(stream, speaker);
        service.OnFrame(stream, pcm, pcm.Length);
        service.OnUtteranceEnd(stream);
    }

    [Fact]
    public void A_transmission_produces_a_pending_line_then_the_text()
    {
        var sink = new Sink(1);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1");

        Assert.True(sink.WaitForFinished(), "no finished transcript arrived");
        var pending = Assert.Single(sink.Pending);
        var finished = Assert.Single(sink.Finished);

        Assert.Equal("VIPER 1-1", pending.Speaker);
        Assert.Equal("", pending.Text);
        // Same id, so the overlay replaces the pending row rather than adding a second.
        Assert.Equal(pending.Id, finished.Id);
        Assert.Equal("utterance 1", finished.Text);
    }

    [Fact]
    public void A_line_carries_the_colour_of_the_radio_it_arrived_on()
    {
        var sink = new Sink(2);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Transmit(service, Rx(Radio2, "bravo"), "TOWER");

        Assert.True(sink.WaitForFinished());
        var byRadio = sink.Finished.ToDictionary(l => l.Speaker, l => l.Color);

        Assert.Equal(Radio1.HudColor, byRadio["VIPER 1-1"]);
        Assert.Equal(Radio2.HudColor, byRadio["TOWER"]);
    }

    [Fact]
    public void Own_transmissions_are_marked_local_and_carry_no_radio()
    {
        var sink = new Sink(1);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Tx, "YOU");

        Assert.True(sink.WaitForFinished());
        var line = Assert.Single(sink.Finished);

        Assert.True(line.IsLocal);
        Assert.Null(line.Channel);
        Assert.Equal(TranscriptionService.LocalTransmitColor, line.Color);
    }

    // The speaker is captured at the start because by the final frame the engine's
    // pending fields may already describe the next transmission.
    [Fact]
    public void The_speaker_is_the_one_who_started_the_transmission()
    {
        var sink = new Sink(1);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        var stream = Rx(Radio1);
        var pcm = Speech(1d);
        service.OnUtteranceStart(stream, "VIPER 1-1");
        service.OnFrame(stream, pcm, pcm.Length);
        service.OnUtteranceStart(Rx(Radio1, "bravo"), "SOMEONE ELSE");
        service.OnUtteranceEnd(stream);

        Assert.True(sink.WaitForFinished());
        Assert.Equal("VIPER 1-1", sink.Finished[0].Speaker);
    }

    [Fact]
    public void Three_radios_receiving_at_once_stay_separate()
    {
        var sink = new Sink(3);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        var a = Rx(Radio1, "alpha");
        var b = Rx(Radio2, "bravo");
        var c = Tx;
        var pcm = Speech(1d);

        service.OnUtteranceStart(a, "ALPHA");
        service.OnUtteranceStart(b, "BRAVO");
        service.OnUtteranceStart(c, "YOU");
        service.OnFrame(a, pcm, pcm.Length);
        service.OnFrame(b, pcm, pcm.Length);
        service.OnFrame(c, pcm, pcm.Length);
        service.OnUtteranceEnd(a);
        service.OnUtteranceEnd(b);
        service.OnUtteranceEnd(c);

        Assert.True(sink.WaitForFinished());
        Assert.Equal(
            new[] { "ALPHA", "BRAVO", "YOU" },
            sink.Finished.Select(l => l.Speaker).OrderBy(s => s).ToArray());
    }

    [Fact]
    public void Receive_transcription_can_be_switched_off()
    {
        var recognizer = new FakeSpeechRecognizer();
        using var service = new TranscriptionService(
            recognizer, new TranscriptionOptions { TranscribeReceive = false });

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(150);

        Assert.Equal(0, recognizer.CallCount);
    }

    [Fact]
    public void Transmit_transcription_can_be_switched_off()
    {
        var recognizer = new FakeSpeechRecognizer();
        using var service = new TranscriptionService(
            recognizer, new TranscriptionOptions { TranscribeTransmit = false });

        Transmit(service, Tx, "YOU");
        Thread.Sleep(150);

        Assert.Equal(0, recognizer.CallCount);
    }

    [Fact]
    public void A_squelch_blip_never_reaches_the_engine()
    {
        var recognizer = new FakeSpeechRecognizer();
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());

        Transmit(service, Rx(Radio1), "VIPER 1-1", seconds: 0.1d);
        Thread.Sleep(150);

        Assert.Equal(0, recognizer.CallCount);
    }

    [Fact]
    public void Frames_for_a_stream_that_never_started_are_ignored()
    {
        var recognizer = new FakeSpeechRecognizer();
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());

        var pcm = Speech(1d);
        service.OnFrame(Rx(Radio1), pcm, pcm.Length);
        service.OnUtteranceEnd(Rx(Radio1));
        Thread.Sleep(150);

        Assert.Equal(0, recognizer.CallCount);
    }

    [Fact]
    public void A_hallucinated_line_is_dropped_rather_than_shown()
    {
        var sink = new Sink(1);
        var recognizer = new FakeSpeechRecognizer(_ => "[BLANK_AUDIO]");
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(300);

        Assert.Single(sink.Pending);
        Assert.Empty(sink.Finished);
    }

    [Fact]
    public void A_segment_the_engine_calls_non_speech_is_dropped()
    {
        var sink = new Sink(1);
        var recognizer = new FakeSpeechRecognizer { NoSpeechProbability = 0.95f };
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(300);

        Assert.Empty(sink.Finished);
    }

    [Fact]
    public void A_long_hold_streams_out_as_continuation_chunks()
    {
        var sink = new Sink(2);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        var stream = Rx(Radio1);
        var oneSecond = Speech(1d);
        service.OnUtteranceStart(stream, "VIPER 1-1");
        for (int i = 0; i < 30; i++) service.OnFrame(stream, oneSecond, oneSecond.Length);
        service.OnUtteranceEnd(stream);

        Assert.True(sink.WaitForFinished());
        Assert.True(sink.Finished.Count >= 2, "a 30 s hold should produce more than one chunk");
        // Distinct ids, so the overlay shows successive lines rather than rewriting one.
        Assert.Equal(
            sink.Finished.Select(l => l.Id).Distinct().Count(),
            sink.Finished.Count);
    }

    [Fact]
    public void A_failing_engine_does_not_stop_later_transmissions()
    {
        var sink = new Sink(1);
        var recognizer = new FakeSpeechRecognizer { ThrowOnTranscribe = new InvalidOperationException("boom") };
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(200);
        Transmit(service, Rx(Radio1), "VIPER 1-1");

        Assert.True(sink.WaitForFinished(), "the worker did not survive an engine failure");
    }

    [Fact]
    public void A_throwing_subscriber_does_not_stop_the_worker()
    {
        var sink = new Sink(1);
        using var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());
        service.TranscriptReady += _ => throw new InvalidOperationException("bad subscriber");
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1");

        Assert.True(sink.WaitForFinished());
    }

    [Fact]
    public void An_engine_that_is_not_ready_is_not_fed()
    {
        var recognizer = new FakeSpeechRecognizer { IsReady = false };
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(200);

        Assert.Equal(0, recognizer.CallCount);
    }

    [Fact]
    public void Overload_drops_the_oldest_utterances_rather_than_growing()
    {
        using var gate = new ManualResetEventSlim(false);
        var recognizer = new FakeSpeechRecognizer { Gate = gate };
        using var service = new TranscriptionService(
            recognizer, new TranscriptionOptions(), queueCapacity: 2);

        for (int i = 0; i < 12; i++) Transmit(service, Rx(Radio1), "VIPER 1-1");

        Assert.True(service.PendingUtterances <= 2, $"queue grew to {service.PendingUtterances}");
        Assert.True(service.DroppedUtterances > 0, "nothing was dropped under overload");
        gate.Set();
    }

    [Fact]
    public void Disposing_while_a_transcription_is_in_flight_does_not_throw()
    {
        using var gate = new ManualResetEventSlim(false);
        var recognizer = new FakeSpeechRecognizer { Gate = gate };
        var service = new TranscriptionService(recognizer, new TranscriptionOptions());

        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(100);

        service.Dispose();
        gate.Set();

        Assert.True(recognizer.Disposed);
    }

    [Fact]
    public void Disposing_twice_is_safe()
    {
        var service = new TranscriptionService(new FakeSpeechRecognizer(), new TranscriptionOptions());

        service.Dispose();
        service.Dispose();
    }

    [Fact]
    public void Audio_arriving_after_disposal_is_ignored()
    {
        var recognizer = new FakeSpeechRecognizer();
        var service = new TranscriptionService(recognizer, new TranscriptionOptions());
        service.Dispose();

        Transmit(service, Rx(Radio1), "VIPER 1-1");

        Assert.Equal(0, recognizer.CallCount);
    }

    // The engine hands over 16 kHz mono, exactly what Whisper wants, so the sample
    // count reaching the recognizer must match the audio captured.
    [Fact]
    public void The_engine_receives_the_audio_at_its_original_length()
    {
        var sink = new Sink(1);
        var recognizer = new FakeSpeechRecognizer();
        using var service = new TranscriptionService(recognizer, new TranscriptionOptions());
        service.TranscriptReady += sink.Handle;

        Transmit(service, Rx(Radio1), "VIPER 1-1", seconds: 2d);

        Assert.True(sink.WaitForFinished());
        Assert.True(recognizer.ReceivedSampleCounts.TryDequeue(out var count));
        Assert.Equal(2 * UtteranceAccumulator.SampleRate, count);
    }

    [Fact]
    public void Options_are_snapshotted_so_later_edits_do_not_change_behaviour()
    {
        var options = new TranscriptionOptions { TranscribeReceive = true };
        var recognizer = new FakeSpeechRecognizer();
        using var service = new TranscriptionService(recognizer, options);

        options.TranscribeReceive = false;
        Transmit(service, Rx(Radio1), "VIPER 1-1");
        Thread.Sleep(200);

        Assert.Equal(1, recognizer.CallCount);
    }

    [Fact]
    public void A_null_recognizer_or_options_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(
            () => new TranscriptionService(null!, new TranscriptionOptions()));
        Assert.Throws<ArgumentNullException>(
            () => new TranscriptionService(new FakeSpeechRecognizer(), null!));
    }
}
