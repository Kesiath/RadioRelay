using System;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// One stored channel preset as seen over the API. Passcodes are reported so a
    /// controller can round-trip a full radio configuration.
    /// </summary>
    public sealed class PresetSnapshot
    {
        public int Channel { get; init; }
        public string Name { get; init; } = "";
        public float Frequency { get; init; }
        public string Passcode { get; init; } = "";
        public bool Encrypted { get; init; }
    }

    /// <summary>
    /// Everything a controlling program can observe about one radio.
    /// </summary>
    public sealed class RadioSnapshot
    {
        public int Index { get; init; }

        /// <summary>Fixed slot name, e.g. "RADIO 1"; addressable and never blank.</summary>
        public string Name { get; init; } = "";

        /// <summary>Operator label when set, otherwise the slot name.</summary>
        public string DisplayName { get; init; } = "";

        public string LocalName { get; init; } = "";
        public float Frequency { get; init; }
        public float DefaultFrequency { get; init; }
        public int Channel { get; init; }
        public string ChannelName { get; init; } = "";
        public string Passcode { get; init; } = "";
        public bool Encrypted { get; init; }
        public bool PoweredOn { get; init; }

        /// <summary>Receive level as the slider carries it, 0-300.</summary>
        public int VolumePercent { get; init; }

        /// <summary>Receive level as a gain, 0.0-3.0.</summary>
        public float Volume { get; init; }

        public string Ear { get; init; } = "both";
        public string HudColor { get; init; } = "";
        public bool IsIntercom { get; init; }
        public int UserCount { get; init; }

        /// <summary>"idle", "transmitting", or "receiving".</summary>
        public string Activity { get; init; } = "idle";

        public bool Transmitting { get; init; }
        public string PttPrimary { get; init; } = "";
        public string PttSecondary { get; init; } = "";
        public PresetSnapshot[] Presets { get; init; } = Array.Empty<PresetSnapshot>();
    }

    /// <summary>
    /// Relay connection state. The server password is write-only.
    /// </summary>
    public sealed class ConnectionSnapshot
    {
        /// <summary>"disconnected", "connecting", "connected", or "error".</summary>
        public string Status { get; init; } = "disconnected";

        public bool Connected { get; init; }
        public string Host { get; init; } = "";
        public int Port { get; init; }
        public string Callsign { get; init; } = "";
        public bool HasPassword { get; init; }
        public int TotalUsers { get; init; }
    }

    public sealed class AudioDeviceSnapshot
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
    }

    public sealed class AudioEndpointSnapshot
    {
        public string? Id { get; init; }
        public string Name { get; init; } = "";
    }

    public sealed class AudioDevicesSnapshot
    {
        public AudioDeviceSnapshot[] Inputs { get; init; } = Array.Empty<AudioDeviceSnapshot>();
        public AudioDeviceSnapshot[] Outputs { get; init; } = Array.Empty<AudioDeviceSnapshot>();
        public AudioEndpointSnapshot[] PassthroughEndpoints { get; init; } = Array.Empty<AudioEndpointSnapshot>();
    }

    /// <summary>
    /// Global audio levels and device selection. Levels are gains where 1.0 is unity.
    /// </summary>
    public sealed class AudioSnapshot
    {
        public int InputDeviceIndex { get; init; }
        public string InputDeviceName { get; init; } = "";
        public int OutputDeviceIndex { get; init; }
        public string OutputDeviceName { get; init; } = "";
        public string? PassthroughDeviceId { get; init; }
        public string PassthroughDeviceName { get; init; } = "";
        public float InputGain { get; init; }
        public float InputClickVolume { get; init; }
        public float OutputClickVolume { get; init; }
        public float TalkOverWarningVolume { get; init; }
        public float PassthroughVolume { get; init; }
        public float ApplicationAmbienceGain { get; init; }
        public bool MicTestActive { get; init; }
    }

    /// <summary>
    /// Client-wide state that is not tied to a single radio.
    /// </summary>
    public sealed class AppSnapshot
    {
        public string Version { get; init; } = "";
        public bool ControlLocked { get; init; }
        public bool StatusBarVisible { get; init; }
        public bool HudEditMode { get; init; }
        public int PttReleaseDelayMs { get; init; }
        public int RadioCount { get; init; }
    }

    /// <summary>
    /// Subtitle and comms-recorder state. Reported so a controlling program can light
    /// a panel lamp or a Stream Deck key without polling the window.
    /// </summary>
    public sealed class TranscriptionSnapshot
    {
        /// <summary>True once the engine is running and audio is being transcribed.</summary>
        public bool SubtitlesEnabled { get; init; }

        /// <summary>True while the speech model is loading, between off and on.</summary>
        public bool SubtitlesStarting { get; init; }

        /// <summary>False when the selected model has not been downloaded yet.</summary>
        public bool ModelInstalled { get; init; }

        /// <summary>Selected model tier id, e.g. "base.en".</summary>
        public string Model { get; init; } = "";

        public string ModelDisplayName { get; init; } = "";

        public bool TranscribeReceive { get; init; }
        public bool TranscribeTransmit { get; init; }

        /// <summary>True while a comms log is being written.</summary>
        public bool Recording { get; init; }

        /// <summary>Path of the log in progress, or null when not recording.</summary>
        public string? RecordingPath { get; init; }

        /// <summary>Transmissions written to the log in progress.</summary>
        public int RecordedTransmissions { get; init; }
    }

    /// <summary>
    /// Full client state in one message, returned by <c>state.get</c>.
    /// </summary>
    public sealed class ControlApiSnapshot
    {
        public AppSnapshot App { get; init; } = new();
        public ConnectionSnapshot Connection { get; init; } = new();
        public AudioSnapshot Audio { get; init; } = new();
        public TranscriptionSnapshot Transcription { get; init; } = new();
        public RadioSnapshot[] Radios { get; init; } = Array.Empty<RadioSnapshot>();
    }

    /// <summary>
    /// Reports which radio changed activity, and who is heard on it.
    /// </summary>
    public sealed class RadioActivitySnapshot
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Activity { get; init; } = "idle";
        public bool Transmitting { get; init; }
        public bool Receiving { get; init; }
        public bool PoweredOn { get; init; }
    }

    /// <summary>
    /// Per-radio listener counts as last reported by the relay server.
    /// </summary>
    public sealed class PresenceSnapshot
    {
        public int TotalUsers { get; init; }
        public PresenceRadioSnapshot[] Radios { get; init; } = Array.Empty<PresenceRadioSnapshot>();
    }

    public sealed class PresenceRadioSnapshot
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public float Frequency { get; init; }
        public int UserCount { get; init; }
        public string[] Members { get; init; } = Array.Empty<string>();
    }
}
