using System;

namespace RadioRelay.Client.Input
{
    /// <summary>
    /// Stores one analog axis assignment. <see cref="Inverted"/> records which end
    /// of the axis travel the operator wants to read as maximum.
    /// </summary>
    public class AxisBinding
    {
        public Guid DeviceGuid { get; set; }
        public JoystickAxis Axis { get; set; }
        public bool Inverted { get; set; }
        public string DisplayName { get; set; } = "";

        /// <summary>Names the axis compactly enough for a narrow binding slot.</summary>
        public string ShortName =>
            Inverted ? $"{JoystickAxes.DisplayName(Axis)} inv" : JoystickAxes.DisplayName(Axis);

        /// <summary>Identifies the physical axis, ignoring travel direction.</summary>
        public string InputKey => $"axis:{DeviceGuid:N}:{(int)Axis}";

        /// <summary>Maps a raw axis position onto the 0-to-1 value this binding drives.</summary>
        public float ValueFor(float position)
        {
            var clamped = Math.Clamp(position, 0f, 1f);
            return Inverted ? 1f - clamped : clamped;
        }

        public override string ToString() => DisplayName;
    }
}
