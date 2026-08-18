using System.Collections.Concurrent;
using RadioRelay.Client.AudioEngineNs;
using RadioRelay.Shared.Audio;

namespace RadioRelay.Tests;

public class AudioThreadingStressTests
{
    [Fact]
    public async Task AudioEngine_tolerates_concurrent_tx_rx_and_dispose_calls()
    {
        var channel = new RadioRelay.Client.Radio.RadioChannel { Name = "Radio", Frequency = 251.000f };
        var engine = new AudioEngine(new List<RadioRelay.Client.Radio.RadioChannel> { channel }, startAudioDevices: false);
        var encoder = new OpusCodec(AudioEngine.SampleRate);
        var frame = encoder.Encode(Tone(550f));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        var errors = new ConcurrentQueue<Exception>();

        Task Run(Action action) => Task.Run(() =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                    action();
            }
            catch (ObjectDisposedException)
            {
                // Ignore disposal races after cancellation, but no other failures.
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
                cts.Cancel();
            }
        });

        ushort sequence = 0;
        var txTask = Run(() =>
        {
            engine.SetTransmitting(channel, true);
            engine.SetTransmitting(channel, false);
        });
        var rxTask = Run(() =>
        {
            var current = unchecked(sequence++);
            engine.OnAudioReceived(new RadioRelay.Shared.Protocol.AudioPacket
            {
                ClientId = Guid.NewGuid(),
                Frequency = channel.Frequency,
                Sequence = current,
                IsTransmissionStart = current % 25 == 0,
                IsTransmissionEnd = current % 25 == 24,
                SenderName = "Remote",
                RadioName = "Radio",
                Payload = frame
            });
        });

        await Task.Delay(100);
        engine.Dispose();
        cts.Cancel();
        await Task.WhenAll(txTask, rxTask).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
    }

    /// <summary>
    /// Counts tap calls per stream so the start/end pairing can be asserted. Records
    /// rather than throws, because throwing from the audio timer would mask the very
    /// ordering problem the test is looking for.
    /// </summary>
    private sealed class CountingVoiceTap : RadioRelay.Client.Transcription.IVoiceTap
    {
        private readonly ConcurrentDictionary<string, int> _depth = new();

        public ConcurrentQueue<string> Violations { get; } = new();
        public int Starts;
        public int Ends;
        public int Frames;
        public int FramesOutsideAnUtterance;

        public void OnUtteranceStart(RadioRelay.Client.Transcription.VoiceStreamId stream, string speaker)
        {
            Interlocked.Increment(ref Starts);
            _depth.AddOrUpdate(Key(stream), 1, (_, d) => d + 1);
        }

        public void OnFrame(RadioRelay.Client.Transcription.VoiceStreamId stream, short[] pcm, int count)
        {
            Interlocked.Increment(ref Frames);
            if (pcm == null || count <= 0) Violations.Enqueue("frame with no audio");
            if (count > pcm!.Length) Violations.Enqueue("frame count exceeds buffer length");
            if (!_depth.TryGetValue(Key(stream), out var depth) || depth <= 0)
                Interlocked.Increment(ref FramesOutsideAnUtterance);
        }

        public void OnUtteranceEnd(RadioRelay.Client.Transcription.VoiceStreamId stream)
        {
            Interlocked.Increment(ref Ends);
            _depth.AddOrUpdate(Key(stream), -1, (_, d) => d - 1);
        }

        private static string Key(RadioRelay.Client.Transcription.VoiceStreamId stream) =>
            $"{stream.Source}|{stream.Channel?.Name}|{stream.RemoteClientId}";
    }

    // The tap runs inside the engine's state lock on the 20 ms timer, so it has to
    // survive the same churn the engine itself is tested against.
    [Fact]
    public async Task The_voice_tap_survives_concurrent_rx_and_dispose_without_losing_utterance_pairing()
    {
        var channel = new RadioRelay.Client.Radio.RadioChannel { Name = "Radio", Frequency = 251.000f };
        var engine = new AudioEngine(new List<RadioRelay.Client.Radio.RadioChannel> { channel }, startAudioDevices: false);
        var tap = new CountingVoiceTap();
        engine.VoiceTap = tap;

        var encoder = new OpusCodec(AudioEngine.SampleRate);
        var frame = encoder.Encode(Tone(550f));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        var errors = new ConcurrentQueue<Exception>();

        ushort sequence = 0;
        var rxTask = Task.Run(() =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var current = unchecked(sequence++);
                    engine.OnAudioReceived(new RadioRelay.Shared.Protocol.AudioPacket
                    {
                        ClientId = Guid.NewGuid(),
                        Frequency = channel.Frequency,
                        Sequence = current,
                        IsTransmissionStart = current % 25 == 0,
                        IsTransmissionEnd = current % 25 == 24,
                        SenderName = "Remote",
                        RadioName = "Radio",
                        Payload = frame
                    });
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { errors.Enqueue(ex); cts.Cancel(); }
        });

        // Detaching mid-flight is what happens when the user switches subtitles off.
        var toggleTask = Task.Run(() =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    engine.VoiceTap = tap;
                    engine.VoiceTap = null;
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { errors.Enqueue(ex); cts.Cancel(); }
        });

        await Task.Delay(200);
        engine.Dispose();
        cts.Cancel();
        await Task.WhenAll(rxTask, toggleTask).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
        Assert.True(tap.Violations.IsEmpty, string.Join(Environment.NewLine, tap.Violations));
        // Detaching mid-transmission can legitimately drop an end, never invent one.
        Assert.True(tap.Ends <= tap.Starts, $"{tap.Ends} ends for {tap.Starts} starts");
    }

    [Fact]
    public async Task JitterBuffer_tolerates_concurrent_network_timer_and_reset_calls()
    {
        var encoder = new OpusCodec(AudioEngine.SampleRate);
        var jitter = new JitterBuffer(new OpusCodec(AudioEngine.SampleRate));
        var frame = encoder.Encode(Tone(440f));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        var errors = new ConcurrentQueue<Exception>();

        Task Run(Action action) => Task.Run(() =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                    action();
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
                cts.Cancel();
            }
        });

        ushort sequence = 0;
        var receiveTask = Run(() =>
        {
            var current = unchecked(sequence++);
            jitter.OnFrameReceived(current, frame, isStart: current % 25 == 0, isEnd: current % 25 == 24);
        });
        var timerTask = Run(() => jitter.Tick());
        var resetTask = Run(() => jitter.Reset());

        await Task.WhenAll(receiveTask, timerTask, resetTask).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
    }

    private static short[] Tone(float frequency)
    {
        var pcm = new short[AudioEngine.SampleRate / 50];
        for (int i = 0; i < pcm.Length; i++)
        {
            float sample = MathF.Sin(MathF.Tau * frequency * i / AudioEngine.SampleRate) * 0.35f;
            pcm[i] = (short)(sample * short.MaxValue);
        }

        return pcm;
    }
}
