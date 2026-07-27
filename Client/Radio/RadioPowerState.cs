using System;

namespace RadioRelay.Client.Radio
{
    /// <summary>
    /// Describes how a radio's power switch presents itself and how it gates the
    /// level carried by the volume slider.
    /// </summary>
    public readonly record struct RadioPowerState(bool IsOn, string ToggleButtonText)
    {
        public static RadioPowerState For(bool poweredOn) =>
            new(poweredOn, poweredOn ? "ON" : "OFF");

        /// <summary>
        /// Volume the audio path receives. A switched-off radio is silent while its
        /// level is kept, so switching back on restores what was set.
        /// </summary>
        public static float EffectiveVolume(bool poweredOn, float level) =>
            poweredOn ? Math.Clamp(level, 0f, RadioChannel.MaxReceiveVolume) : 0f;
    }
}
