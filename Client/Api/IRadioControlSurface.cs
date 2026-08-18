using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Fields of a radio a caller may change. Null leaves a field alone, so one
    /// type serves both the focused commands and the batch <c>radio.set</c>.
    /// </summary>
    public sealed class RadioUpdate
    {
        /// <summary>Applied before the other fields, since selecting a preset loads its tuning.</summary>
        public int? Channel { get; set; }

        public float? Frequency { get; set; }
        public string? Passcode { get; set; }
        public string? ChannelName { get; set; }
        public string? Name { get; set; }
        public int? VolumePercent { get; set; }
        public bool? PoweredOn { get; set; }
        public bool? TogglePower { get; set; }
        public RadioEar? Ear { get; set; }
        public int? HudColorArgb { get; set; }

        public bool IsEmpty =>
            Channel == null && Frequency == null && Passcode == null && ChannelName == null &&
            Name == null && VolumePercent == null && PoweredOn == null && TogglePower == null &&
            Ear == null && HudColorArgb == null;
    }

    /// <summary>
    /// Fields of one stored channel preset a caller may change.
    /// </summary>
    public sealed class RadioPresetUpdate
    {
        public string? Name { get; set; }
        public float? Frequency { get; set; }
        public string? Passcode { get; set; }

        public bool IsEmpty => Name == null && Frequency == null && Passcode == null;
    }

    public sealed class ConnectionUpdate
    {
        public string? Host { get; set; }
        public int? Port { get; set; }
        public string? Password { get; set; }
        public string? Callsign { get; set; }

        public bool IsEmpty => Host == null && Port == null && Password == null && Callsign == null;
    }

    public sealed class AudioUpdate
    {
        public int? InputDeviceIndex { get; set; }
        public int? OutputDeviceIndex { get; set; }
        public float? InputGain { get; set; }
        public float? InputClickVolume { get; set; }
        public float? OutputClickVolume { get; set; }
        public float? TalkOverWarningVolume { get; set; }
        public float? PassthroughVolume { get; set; }
        public float? ApplicationAmbienceGain { get; set; }
        public bool? MicTestActive { get; set; }

        public bool IsEmpty =>
            InputDeviceIndex == null && OutputDeviceIndex == null && InputGain == null &&
            InputClickVolume == null && OutputClickVolume == null && TalkOverWarningVolume == null &&
            PassthroughVolume == null && ApplicationAmbienceGain == null && MicTestActive == null;
    }

    public sealed class AppUpdate
    {
        public bool? ControlLocked { get; set; }
        public bool? StatusBarVisible { get; set; }
        public int? PttReleaseDelayMs { get; set; }

        public bool IsEmpty => ControlLocked == null && StatusBarVisible == null && PttReleaseDelayMs == null;
    }

    /// <summary>
    /// Everything the control API is allowed to do to the running client. The
    /// implementation marshals onto the UI thread; callers may use it from any
    /// thread and should expect <see cref="ControlApiException"/> for bad input.
    /// </summary>
    public interface IRadioControlSurface
    {
        ControlApiSnapshot GetSnapshot();

        RadioSnapshot[] GetRadios();

        /// <summary>Throws <see cref="ControlApiException"/> when the index has no radio.</summary>
        RadioSnapshot GetRadio(int radioIndex);

        RadioSnapshot ApplyRadioUpdate(int radioIndex, RadioUpdate update);

        RadioSnapshot AdjustRadioVolume(int radioIndex, int deltaPercent);

        RadioSnapshot SetRadioPreset(int radioIndex, int channel, RadioPresetUpdate update);

        /// <summary>Keys or unkeys the radio exactly as a bound PTT would.</summary>
        RadioSnapshot SetRadioTransmit(int radioIndex, bool transmit);

        ConnectionSnapshot GetConnection();

        ConnectionSnapshot ApplyConnectionUpdate(ConnectionUpdate update);

        ConnectionSnapshot SetConnected(bool connected);

        AudioSnapshot GetAudio();

        AudioDevicesSnapshot GetAudioDevices();

        AudioSnapshot ApplyAudioUpdate(AudioUpdate update);

        AppSnapshot GetApp();

        AppSnapshot ApplyAppUpdate(AppUpdate update);

        /// <summary>Current subtitle and comms-recorder state.</summary>
        TranscriptionSnapshot GetTranscription();

        void SaveSettings();
    }
}
