using System;
using System.Windows.Forms;

namespace RadioRelay.Client.Input
{
    public enum PttBindingType { Keyboard, JoystickButton, MouseButton }

    public static class MousePttButtons
    {
        public const int XButton1 = 1; // Usually mouse button 4 or Back.
        public const int XButton2 = 2; // Usually mouse button 5 or Forward.

        public static string DisplayName(int button) => button switch
        {
            XButton1 => "Mouse Button 4",
            XButton2 => "Mouse Button 5",
            _ => $"Mouse Button {button}"
        };
    }

    /// <summary>
    /// Stores one keyboard, mouse, or joystick PTT trigger.
    /// </summary>
    public class PttBinding
    {
        public PttBindingType Type { get; set; } = PttBindingType.Keyboard;

        // Keyboard binding.
        public int KeyCode { get; set; } = 0x14; // VK_CAPITAL.

        // Joystick or gamepad binding.
        public Guid DeviceGuid { get; set; } = Guid.Empty;
        public int ButtonIndex { get; set; }

        public string DisplayName { get; set; } = "Keyboard: Caps Lock";

        /// <summary>
        /// Names the binding compactly enough for a narrow button, keeping the
        /// input type visible so similar codes stay distinguishable.
        /// </summary>
        public string ShortName => Type switch
        {
            PttBindingType.Keyboard => $"Key {(Keys)KeyCode}",
            PttBindingType.MouseButton => $"Mouse {ButtonIndex + 3}",
            PttBindingType.JoystickButton => $"Joy {ButtonIndex + 1}",
            _ => DisplayName
        };

        /// <summary>
        /// Identifies the physical input so bindings sharing one control can be
        /// detected regardless of which action they drive.
        /// </summary>
        public string InputKey => Type switch
        {
            PttBindingType.Keyboard => $"keyboard:{KeyCode}",
            PttBindingType.MouseButton => $"mouse:{ButtonIndex}",
            _ => $"joystick:{DeviceGuid:N}:{ButtonIndex}"
        };

        public override string ToString() => DisplayName;
    }
}
