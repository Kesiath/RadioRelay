using System.Collections.Concurrent;
using RadioRelay.Client.AudioEngineNs;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;
using RadioRelay.Shared.Audio;
using RadioRelay.Shared.Protocol;

namespace RadioRelay.Tests;

/// <summary>
/// Drives a whole transmission through the engine and checks what the transcription
/// tap actually sees. The stress test proves the tap survives churn; this proves it
/// receives the right thing in the first place.
/// </summary>
public class AudioEngineVoiceTapTests
{
    private sealed record TapCall(string Kind, VoiceStreamId Stream, string Speaker, short[]? Pcm);

    private sealed class RecordingVoiceTap : IVoiceTap
    {
        private readonly ManualResetEventSlim _ended = new(false);

        public ConcurrentQueue<TapCall> Calls { get; } = new();

        public void OnUtteranceStart(VoiceStreamId stream, string speaker) =>
            Calls.Enqueue(new TapCall("start", stream, speaker, null));

        public void OnFrame(VoiceStreamId stream, short[] pcm, int count)
        {
            // The engine reuses its decode buffer, so a real tap must copy. Copying
            // here also proves the frame contents are readable at this point.
            var copy = new short[count];
            System.Array.Copy(pcm, copy, count);
            Calls.Enqueue(new TapCall("frame", stream, "", copy));
        }

        public void OnUtteranceEnd(VoiceStreamId stream)
        {
            Calls.Enqueue(new TapCall("end", stream, "", null));
            _ended.Set();
        }

        public bool WaitForEnd(int seconds = 5) => _ended.Wait(TimeSpan.FromSeconds(seconds));
    }

    private static short[] Tone(float frequency)
    {
        var pcm = new short[OpusCodec.FrameSize];
        for (int i = 0; i < pcm.Length; i++)
        {
            var t = i / (double)AudioEngine.SampleRate;
            pcm[i] = (short)(Math.Sin(2 * Math.PI * frequency * t) * 12000);
        }

        return pcm;
    }

    [Fact]
    public void A_full_transmission_reaches_the_tap_as_start_frames_and_end()
    {
        var channel = new RadioChannel { Name = "RADIO 1", Frequency = 251.000f };
        using var engine = new AudioEngine(new List<RadioChannel> { channel }, startAudioDevices: false);
        var tap = new RecordingVoiceTap();
        engine.VoiceTap = tap;

        var encoder = new OpusCodec(AudioEngine.SampleRate);
        var payload = encoder.Encode(Tone(550f));
        var sender = Guid.NewGuid();

        const int frameCount = 30;
        for (ushort i = 0; i < frameCount; i++)
        {
            engine.OnAudioReceived(new AudioPacket
            {
                ClientId = sender,
                Frequency = channel.Frequency,
                Sequence = i,
                IsTransmissionStart = i == 0,
                IsTransmissionEnd = i == frameCount - 1,
                SenderName = "VIPER 1-1",
                RadioName = "RADIO 1",
                Payload = payload
            });
        }

        Assert.True(tap.WaitForEnd(), "the transmission never reached the tap");

        var calls = tap.Calls.ToArray();
        Assert.Equal("start", calls[0].Kind);
        Assert.Equal("end", calls[^1].Kind);
        Assert.Contains(calls, c => c.Kind == "frame");

        // The speaker has to be the sender's callsign, captured at the first frame.
        Assert.Equal("VIPER 1-1", calls[0].Speaker);

        // Every call must key the same stream, or the accumulator would split the
        // utterance across two buffers and lose half of it.
        var stream = calls[0].Stream;
        Assert.All(calls, c => Assert.Equal(stream, c.Stream));
        Assert.Equal(TranscriptSource.RemoteRx, stream.Source);
        Assert.Equal(channel, stream.Channel);
    }

    [Fact]
    public void Tapped_frames_carry_full_length_audio_that_is_not_silence()
    {
        var channel = new RadioChannel { Name = "RADIO 1", Frequency = 251.000f };
        using var engine = new AudioEngine(new List<RadioChannel> { channel }, startAudioDevices: false);
        var tap = new RecordingVoiceTap();
        engine.VoiceTap = tap;

        var encoder = new OpusCodec(AudioEngine.SampleRate);
        var payload = encoder.Encode(Tone(550f));
        var sender = Guid.NewGuid();

        const int frameCount = 30;
        for (ushort i = 0; i < frameCount; i++)
        {
            engine.OnAudioReceived(new AudioPacket
            {
                ClientId = sender,
                Frequency = channel.Frequency,
                Sequence = i,
                IsTransmissionStart = i == 0,
                IsTransmissionEnd = i == frameCount - 1,
                SenderName = "VIPER 1-1",
                RadioName = "RADIO 1",
                Payload = payload
            });
        }

        Assert.True(tap.WaitForEnd());

        var frames = tap.Calls.Where(c => c.Kind == "frame").ToArray();
        Assert.NotEmpty(frames);
        Assert.All(frames, f => Assert.Equal(OpusCodec.FrameSize, f.Pcm!.Length));

        // Tapped before the receive DSP, so this is the decoded tone rather than the
        // noised and filtered signal the user hears. It must clear the silence gate.
        var loudest = frames.Max(f => UtteranceAccumulator.Rms(f.Pcm!, f.Pcm!.Length));
        Assert.True(
            loudest > UtteranceAccumulator.SilenceRmsThreshold,
            $"tapped audio looked like silence (rms {loudest:F5})");
    }

    // Keying three radios sends the same microphone audio to all of them, so the
    // transcript must be one line, not three copies of the same sentence.
    [Fact]
    public void Keying_several_radios_produces_a_single_local_utterance()
    {
        var radios = new List<RadioChannel>
        {
            new() { Name = "RADIO 1", Frequency = 251.000f },
            new() { Name = "RADIO 2", Frequency = 305.000f },
            new() { Name = "RADIO 3", Frequency = 100.000f }
        };
        using var engine = new AudioEngine(radios, startAudioDevices: false);
        var tap = new RecordingVoiceTap();
        engine.VoiceTap = tap;

        foreach (var radio in radios) engine.SetTransmitting(radio, true);
        foreach (var radio in radios) engine.SetTransmitting(radio, false);

        var calls = tap.Calls.ToArray();
        Assert.Single(calls.Where(c => c.Kind == "start"));
        Assert.Single(calls.Where(c => c.Kind == "end"));

        var stream = calls[0].Stream;
        Assert.Equal(TranscriptSource.LocalTx, stream.Source);
        // No radio, which is what keeps the three keyed radios collapsed into one line.
        Assert.Null(stream.Channel);
    }

    [Fact]
    public void Releasing_the_last_keyed_radio_is_what_ends_the_local_utterance()
    {
        var radios = new List<RadioChannel>
        {
            new() { Name = "RADIO 1", Frequency = 251.000f },
            new() { Name = "RADIO 2", Frequency = 305.000f }
        };
        using var engine = new AudioEngine(radios, startAudioDevices: false);
        var tap = new RecordingVoiceTap();
        engine.VoiceTap = tap;

        engine.SetTransmitting(radios[0], true);
        engine.SetTransmitting(radios[1], true);
        engine.SetTransmitting(radios[0], false);

        // One radio is still keyed, so the operator is still talking.
        Assert.Empty(tap.Calls.Where(c => c.Kind == "end"));

        engine.SetTransmitting(radios[1], false);

        Assert.Single(tap.Calls.Where(c => c.Kind == "end"));
    }

    [Fact]
    public void The_local_utterance_is_attributed_to_this_client_callsign()
    {
        var radio = new RadioChannel { Name = "RADIO 1", Frequency = 251.000f };
        using var engine = new AudioEngine(new List<RadioChannel> { radio }, startAudioDevices: false)
        {
            Callsign = "VIPER 1-2"
        };
        var tap = new RecordingVoiceTap();
        engine.VoiceTap = tap;

        engine.SetTransmitting(radio, true);
        engine.SetTransmitting(radio, false);

        Assert.Equal("VIPER 1-2", tap.Calls.First(c => c.Kind == "start").Speaker);
    }

    [Fact]
    public void No_tap_means_no_work_and_no_failures()
    {
        var channel = new RadioChannel { Name = "RADIO 1", Frequency = 251.000f };
        using var engine = new AudioEngine(new List<RadioChannel> { channel }, startAudioDevices: false);
        Assert.Null(engine.VoiceTap);

        var encoder = new OpusCodec(AudioEngine.SampleRate);
        var payload = encoder.Encode(Tone(550f));
        var sender = Guid.NewGuid();

        for (ushort i = 0; i < 30; i++)
        {
            engine.OnAudioReceived(new AudioPacket
            {
                ClientId = sender,
                Frequency = channel.Frequency,
                Sequence = i,
                IsTransmissionStart = i == 0,
                IsTransmissionEnd = i == 29,
                SenderName = "VIPER 1-1",
                RadioName = "RADIO 1",
                Payload = payload
            });
        }

        Thread.Sleep(300);
    }
}
