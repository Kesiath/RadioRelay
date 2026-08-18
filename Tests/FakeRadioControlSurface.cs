using System;
using System.Collections.Generic;
using System.Linq;
using RadioRelay.Client.Api;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

/// <summary>
/// In-memory stand-in for the running client, so the control API can be exercised
/// without a window, an audio device, or a relay server.
/// </summary>
public sealed class FakeRadioControlSurface : IRadioControlSurface
{
    private readonly List<FakeRadio> _radios;

    public FakeRadioControlSurface(int radioCount = 3)
    {
        _radios = Enumerable.Range(0, radioCount)
            .Select(index => new FakeRadio(index, $"RADIO {index + 1}"))
            .ToList();
    }

    public ConnectionSnapshot Connection { get; private set; } = new()
    {
        Status = "disconnected",
        Host = "127.0.0.1",
        Port = 2302
    };

    public AudioSnapshot Audio { get; private set; } = new()
    {
        InputDeviceIndex = 0,
        OutputDeviceIndex = 0,
        InputGain = 1f,
        InputClickVolume = 1f,
        OutputClickVolume = 1f,
        TalkOverWarningVolume = 1f,
        PassthroughVolume = 1f,
        ApplicationAmbienceGain = 0.38f
    };

    public AppSnapshot App { get; private set; } = new()
    {
        Version = "test",
        PttReleaseDelayMs = 200,
        StatusBarVisible = true,
        RadioCount = 3
    };

    public int SaveCount { get; private set; }

    public bool IsTransmitting(int radioIndex) => _radios[radioIndex].Transmitting;

    public ControlApiSnapshot GetSnapshot() => new()
    {
        App = App,
        Connection = Connection,
        Audio = Audio,
        Transcription = Transcription,
        Radios = GetRadios()
    };

    public RadioSnapshot[] GetRadios() => _radios.Select(radio => radio.ToSnapshot()).ToArray();

    public RadioSnapshot GetRadio(int radioIndex) => Require(radioIndex).ToSnapshot();

    public RadioSnapshot ApplyRadioUpdate(int radioIndex, RadioUpdate update)
    {
        var radio = Require(radioIndex);

        if (update.Channel.HasValue)
        {
            if (update.Channel.Value is < 1 or > RadioChannel.PresetCount)
                throw ControlApiException.InvalidParams("Channel must be 1-9.");
            radio.Channel = update.Channel.Value;
        }

        if (update.Frequency.HasValue)
        {
            if (update.Frequency.Value is < 2f or > 999f)
                throw ControlApiException.InvalidParams("Frequency must be 2-999 MHz.");
            radio.Frequency = update.Frequency.Value;
        }

        if (update.VolumePercent.HasValue)
        {
            if (update.VolumePercent.Value is < 0 or > 300)
                throw ControlApiException.InvalidParams("Volume must be 0-300 percent.");
            radio.VolumePercent = update.VolumePercent.Value;
        }

        if (update.Passcode != null) radio.Passcode = update.Passcode;
        if (update.ChannelName != null) radio.ChannelName = update.ChannelName;
        if (update.Name != null) radio.LocalName = update.Name;
        if (update.Ear.HasValue) radio.Ear = update.Ear.Value;
        if (update.HudColorArgb.HasValue) radio.HudColorArgb = update.HudColorArgb.Value;

        if (update.TogglePower == true) radio.PoweredOn = !radio.PoweredOn;
        else if (update.PoweredOn.HasValue) radio.PoweredOn = update.PoweredOn.Value;

        return radio.ToSnapshot();
    }

    public RadioSnapshot AdjustRadioVolume(int radioIndex, int deltaPercent)
    {
        var radio = Require(radioIndex);
        radio.VolumePercent = Math.Clamp(radio.VolumePercent + deltaPercent, 0, 300);
        return radio.ToSnapshot();
    }

    public RadioSnapshot SetRadioPreset(int radioIndex, int channel, RadioPresetUpdate update)
    {
        var radio = Require(radioIndex);
        if (channel is < 1 or > RadioChannel.PresetCount)
            throw ControlApiException.InvalidParams("Channel must be 1-9.");

        var preset = radio.Presets[channel - 1];
        radio.Presets[channel - 1] = new PresetSnapshot
        {
            Channel = channel,
            Name = update.Name ?? preset.Name,
            Frequency = update.Frequency ?? preset.Frequency,
            Passcode = update.Passcode ?? preset.Passcode,
            Encrypted = !string.IsNullOrWhiteSpace(update.Passcode ?? preset.Passcode)
        };
        return radio.ToSnapshot();
    }

    public RadioSnapshot SetRadioTransmit(int radioIndex, bool transmit)
    {
        var radio = Require(radioIndex);
        if (transmit && !radio.PoweredOn)
            throw ControlApiException.Failed($"{radio.Name} is switched off.");

        radio.Transmitting = transmit;
        return radio.ToSnapshot();
    }

    public ConnectionSnapshot GetConnection() => Connection;

    public ConnectionSnapshot ApplyConnectionUpdate(ConnectionUpdate update)
    {
        Connection = new ConnectionSnapshot
        {
            Status = Connection.Status,
            Connected = Connection.Connected,
            Host = update.Host ?? Connection.Host,
            Port = update.Port ?? Connection.Port,
            Callsign = update.Callsign ?? Connection.Callsign,
            HasPassword = update.Password != null ? update.Password.Length > 0 : Connection.HasPassword,
            TotalUsers = Connection.TotalUsers
        };
        return Connection;
    }

    public ConnectionSnapshot SetConnected(bool connected)
    {
        Connection = new ConnectionSnapshot
        {
            Status = connected ? "connected" : "disconnected",
            Connected = connected,
            Host = Connection.Host,
            Port = Connection.Port,
            Callsign = Connection.Callsign,
            HasPassword = Connection.HasPassword,
            TotalUsers = Connection.TotalUsers
        };
        return Connection;
    }

    public AudioSnapshot GetAudio() => Audio;

    public AudioDevicesSnapshot GetAudioDevices() => new()
    {
        Inputs = new[] { new AudioDeviceSnapshot { Index = 0, Name = "Fake microphone" } },
        Outputs = new[] { new AudioDeviceSnapshot { Index = 0, Name = "Fake speakers" } }
    };

    public AudioSnapshot ApplyAudioUpdate(AudioUpdate update)
    {
        Audio = new AudioSnapshot
        {
            InputDeviceIndex = update.InputDeviceIndex ?? Audio.InputDeviceIndex,
            OutputDeviceIndex = update.OutputDeviceIndex ?? Audio.OutputDeviceIndex,
            InputGain = update.InputGain ?? Audio.InputGain,
            InputClickVolume = update.InputClickVolume ?? Audio.InputClickVolume,
            OutputClickVolume = update.OutputClickVolume ?? Audio.OutputClickVolume,
            TalkOverWarningVolume = update.TalkOverWarningVolume ?? Audio.TalkOverWarningVolume,
            PassthroughVolume = update.PassthroughVolume ?? Audio.PassthroughVolume,
            ApplicationAmbienceGain = update.ApplicationAmbienceGain ?? Audio.ApplicationAmbienceGain,
            MicTestActive = update.MicTestActive ?? Audio.MicTestActive
        };
        return Audio;
    }

    public AppSnapshot GetApp() => App;

    public TranscriptionSnapshot Transcription { get; set; } = new();

    public TranscriptionSnapshot GetTranscription() => Transcription;

    public AppSnapshot ApplyAppUpdate(AppUpdate update)
    {
        App = new AppSnapshot
        {
            Version = App.Version,
            ControlLocked = update.ControlLocked ?? App.ControlLocked,
            StatusBarVisible = update.StatusBarVisible ?? App.StatusBarVisible,
            HudEditMode = App.HudEditMode,
            PttReleaseDelayMs = update.PttReleaseDelayMs ?? App.PttReleaseDelayMs,
            RadioCount = App.RadioCount
        };
        return App;
    }

    public void SaveSettings() => SaveCount++;

    private FakeRadio Require(int radioIndex)
    {
        if (radioIndex < 0 || radioIndex >= _radios.Count)
            throw ControlApiException.InvalidParams($"No radio at index {radioIndex}.");
        return _radios[radioIndex];
    }

    private sealed class FakeRadio
    {
        public FakeRadio(int index, string name)
        {
            Index = index;
            Name = name;
            Presets = Enumerable.Range(1, RadioChannel.PresetCount)
                .Select(channel => new PresetSnapshot { Channel = channel, Frequency = 251.000f })
                .ToArray();
        }

        public int Index { get; }
        public string Name { get; }
        public string LocalName { get; set; } = "";
        public float Frequency { get; set; } = 251.000f;
        public int Channel { get; set; } = 1;
        public string ChannelName { get; set; } = "";
        public string Passcode { get; set; } = "";
        public bool PoweredOn { get; set; } = true;
        public int VolumePercent { get; set; } = 100;
        public RadioEar Ear { get; set; } = RadioEar.Both;
        public int HudColorArgb { get; set; } = unchecked((int)0xFF5AA0EB);
        public bool Transmitting { get; set; }
        public PresetSnapshot[] Presets { get; }

        public RadioSnapshot ToSnapshot() => new()
        {
            Index = Index,
            Name = Name,
            DisplayName = string.IsNullOrWhiteSpace(LocalName) ? Name : LocalName,
            LocalName = LocalName,
            Frequency = Frequency,
            DefaultFrequency = 251.000f,
            Channel = Channel,
            ChannelName = ChannelName,
            Passcode = Passcode,
            Encrypted = !string.IsNullOrWhiteSpace(Passcode),
            PoweredOn = PoweredOn,
            VolumePercent = VolumePercent,
            Volume = VolumePercent / 100f,
            Ear = ControlApiParameters.FormatEar(Ear),
            HudColor = ControlApiParameters.FormatHudColor(HudColorArgb),
            UserCount = 0,
            Activity = Transmitting ? "transmitting" : "idle",
            Transmitting = Transmitting,
            Presets = Presets
        };
    }
}
