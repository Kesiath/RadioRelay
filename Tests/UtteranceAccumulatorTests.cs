using System;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class UtteranceAccumulatorTests
{
    private static readonly RadioChannel Radio = new() { Name = "RADIO 1", Frequency = 251.000f };

    private static VoiceStreamId Stream(string clientId = "alpha") =>
        new(TranscriptSource.RemoteRx, Radio, clientId);

    /// <summary>Loud enough to clear the silence gate.</summary>
    private static short[] Speech(int samples, short amplitude = 8000)
    {
        var pcm = new short[samples];
        for (int i = 0; i < samples; i++) pcm[i] = (short)(i % 2 == 0 ? amplitude : -amplitude);
        return pcm;
    }

    private static int SecondsToSamples(double seconds) =>
        (int)(seconds * UtteranceAccumulator.SampleRate);

    [Fact]
    public void Nothing_is_produced_before_a_transmission_starts()
    {
        var accumulator = new UtteranceAccumulator(Stream());

        Assert.False(accumulator.IsActive);
        Assert.Null(accumulator.Append(Speech(320), 320));
        Assert.Null(accumulator.End());
    }

    [Fact]
    public void A_normal_transmission_produces_one_job()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        accumulator.Append(Speech(SecondsToSamples(2)), SecondsToSamples(2));

        var job = accumulator.End();

        Assert.NotNull(job);
        Assert.Equal(SecondsToSamples(2), job!.SampleCount);
        Assert.Equal("VIPER 1-1", job.Speaker);
        Assert.Equal(Radio, job.Channel);
        Assert.False(job.IsContinuation);
        Assert.Equal(0, job.Sequence);
        Assert.Equal(2d, job.DurationSeconds, precision: 3);
    }

    // A squelch blip or an accidental PTT tap; Whisper invents speech from these.
    [Fact]
    public void A_transmission_under_the_minimum_length_is_discarded()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        accumulator.Append(Speech(UtteranceAccumulator.MinSamples - 1), UtteranceAccumulator.MinSamples - 1);

        Assert.Null(accumulator.End());
    }

    [Fact]
    public void A_transmission_at_the_minimum_length_is_kept()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        accumulator.Append(Speech(UtteranceAccumulator.MinSamples), UtteranceAccumulator.MinSamples);

        Assert.NotNull(accumulator.End());
    }

    // Someone keyed up with a muted or dead microphone.
    [Fact]
    public void A_long_but_silent_transmission_is_discarded()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        var silence = new short[SecondsToSamples(3)];
        accumulator.Append(silence, silence.Length);

        Assert.Null(accumulator.End());
    }

    [Fact]
    public void Very_quiet_audio_still_counts_as_silence()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        var faint = Speech(SecondsToSamples(3), amplitude: 40);
        accumulator.Append(faint, faint.Length);

        Assert.Null(accumulator.End());
    }

    // A transmission whose first and last frame land on the same tick is legal.
    [Fact]
    public void A_transmission_that_starts_and_ends_immediately_yields_nothing_and_does_not_throw()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");

        Assert.Null(accumulator.End());
        Assert.False(accumulator.IsActive);
    }

    [Fact]
    public void Null_and_empty_frames_are_ignored()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");

        Assert.Null(accumulator.Append(null, 320));
        Assert.Null(accumulator.Append(Speech(320), 0));
        Assert.Equal(0, accumulator.BufferedSamples);
    }

    [Fact]
    public void A_frame_shorter_than_its_stated_count_is_clamped_rather_than_overrunning()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");

        accumulator.Append(Speech(100), count: 5000);

        Assert.Equal(100, accumulator.BufferedSamples);
    }

    // A five-minute PTT hold must stream out in chunks, not grow without limit.
    [Fact]
    public void Holding_ptt_past_the_chunk_cap_flushes_a_continuation()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");

        var oneSecond = Speech(UtteranceAccumulator.SampleRate);
        UtteranceJob? flushed = null;
        for (int i = 0; i < 26 && flushed == null; i++)
            flushed = accumulator.Append(oneSecond, oneSecond.Length);

        Assert.NotNull(flushed);
        Assert.Equal(UtteranceAccumulator.MaxSamples, flushed!.SampleCount);
        Assert.False(flushed.IsContinuation);
        Assert.Equal(0, flushed.Sequence);

        var tail = accumulator.End();
        Assert.NotNull(tail);
        Assert.True(tail!.IsContinuation);
        Assert.Equal(1, tail.Sequence);
    }

    [Fact]
    public void The_buffer_never_exceeds_the_chunk_cap()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");

        var oneSecond = Speech(UtteranceAccumulator.SampleRate);
        for (int i = 0; i < 40; i++)
        {
            accumulator.Append(oneSecond, oneSecond.Length);
            Assert.True(accumulator.BufferedSamples <= UtteranceAccumulator.MaxSamples);
        }
    }

    // The flushed job holds the old array; the accumulator must not keep writing into it.
    [Fact]
    public void A_flushed_chunk_is_not_overwritten_by_later_audio()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");

        var loud = Speech(UtteranceAccumulator.SampleRate, amplitude: 9000);
        UtteranceJob? flushed = null;
        for (int i = 0; i < 26 && flushed == null; i++)
            flushed = accumulator.Append(loud, loud.Length);

        Assert.NotNull(flushed);
        var sampleBefore = flushed!.Pcm[0];

        var quiet = Speech(UtteranceAccumulator.SampleRate, amplitude: 1000);
        for (int i = 0; i < 5; i++) accumulator.Append(quiet, quiet.Length);

        Assert.Equal(sampleBefore, flushed.Pcm[0]);
    }

    [Fact]
    public void Restarting_abandons_a_transmission_left_in_flight()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        accumulator.Append(Speech(SecondsToSamples(2)), SecondsToSamples(2));

        accumulator.Start("TOWER");

        Assert.Equal(0, accumulator.BufferedSamples);
        Assert.Equal("TOWER", accumulator.Speaker);
    }

    [Fact]
    public void Reset_clears_everything_and_stays_safe_to_call_twice()
    {
        var accumulator = new UtteranceAccumulator(Stream());
        accumulator.Start("VIPER 1-1");
        accumulator.Append(Speech(SecondsToSamples(2)), SecondsToSamples(2));

        accumulator.Reset();
        accumulator.Reset();

        Assert.False(accumulator.IsActive);
        Assert.Equal(0, accumulator.BufferedSamples);
        Assert.Null(accumulator.End());
    }

    [Fact]
    public void The_capture_time_comes_from_the_supplied_clock()
    {
        var moment = new DateTime(2026, 8, 17, 14, 32, 5, DateTimeKind.Utc);
        var accumulator = new UtteranceAccumulator(Stream(), () => moment);
        accumulator.Start("VIPER 1-1");
        accumulator.Append(Speech(SecondsToSamples(1)), SecondsToSamples(1));

        Assert.Equal(moment, accumulator.End()!.CapturedUtc);
    }

    [Fact]
    public void Local_transmissions_carry_no_radio()
    {
        var accumulator = new UtteranceAccumulator(
            new VoiceStreamId(TranscriptSource.LocalTx, null, ""));
        accumulator.Start("YOU");
        accumulator.Append(Speech(SecondsToSamples(1)), SecondsToSamples(1));

        var job = accumulator.End();

        Assert.NotNull(job);
        Assert.Null(job!.Channel);
        Assert.Equal(TranscriptSource.LocalTx, job.Source);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rms_of_nothing_is_zero(int count)
    {
        Assert.Equal(0d, UtteranceAccumulator.Rms(new short[10], count));
    }

    [Fact]
    public void Rms_of_a_full_scale_square_wave_is_one()
    {
        var pcm = new short[100];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = short.MaxValue;

        Assert.Equal(1d, UtteranceAccumulator.Rms(pcm, pcm.Length), precision: 3);
    }
}
