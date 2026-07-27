using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RadioRelay.Client.Input
{
    /// <summary>
    /// Modifier keys that can qualify a keyboard binding. Left and right keys are
    /// treated as the same modifier.
    /// </summary>
    [Flags]
    public enum PttModifiers
    {
        None = 0,
        Control = 1,
        Alt = 2,
        Shift = 4
    }

    /// <summary>
    /// Reads live modifier state and classifies modifier virtual-key codes.
    /// </summary>
    public static class KeyboardModifiers
    {
        private const int VkShift = 0x10;
        private const int VkControl = 0x11;
        private const int VkAlt = 0x12;
        private const int VkLeftShift = 0xA0;
        private const int VkRightShift = 0xA1;
        private const int VkLeftControl = 0xA2;
        private const int VkRightControl = 0xA3;
        private const int VkLeftAlt = 0xA4;
        private const int VkRightAlt = 0xA5;

        /// <summary>
        /// Modifiers physically held right now. Read from the OS rather than tracked,
        /// so a keystroke missed while the app was inactive cannot leave a stuck state.
        /// </summary>
        public static PttModifiers Current
        {
            get
            {
                var held = PttModifiers.None;
                if (IsDown(VkControl)) held |= PttModifiers.Control;
                if (IsDown(VkAlt)) held |= PttModifiers.Alt;
                if (IsDown(VkShift)) held |= PttModifiers.Shift;
                return held;
            }
        }

        /// <summary>
        /// Maps a modifier virtual-key code onto its modifier, or
        /// <see cref="PttModifiers.None"/> for any other key.
        /// </summary>
        public static PttModifiers ForKey(int virtualKey) => virtualKey switch
        {
            VkControl or VkLeftControl or VkRightControl => PttModifiers.Control,
            VkAlt or VkLeftAlt or VkRightAlt => PttModifiers.Alt,
            VkShift or VkLeftShift or VkRightShift => PttModifiers.Shift,
            _ => PttModifiers.None
        };

        public static bool IsModifierKey(int virtualKey) => ForKey(virtualKey) != PttModifiers.None;

        /// <summary>
        /// Renders modifiers in a fixed order so one combination always reads the same.
        /// </summary>
        public static string Describe(PttModifiers modifiers)
        {
            if (modifiers == PttModifiers.None) return "";
            var text = "";
            if (modifiers.HasFlag(PttModifiers.Control)) text += "Ctrl+";
            if (modifiers.HasFlag(PttModifiers.Alt)) text += "Alt+";
            if (modifiers.HasFlag(PttModifiers.Shift)) text += "Shift+";
            return text;
        }

        /// <summary>Names a key together with the modifiers that qualify it.</summary>
        public static string DescribeCombination(PttModifiers modifiers, int virtualKey) =>
            Describe(modifiers) + (Keys)virtualKey;

        // Physical state, not the calling thread's queue: RadioRelay reads modifiers
        // while another application holds focus, where GetKeyState would be stale.
        private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);
    }
}
