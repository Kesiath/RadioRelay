using System;
using System.Collections.Generic;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Input
{
    /// <summary>
    /// Identifies what a hotkey does when its bound input is pressed.
    /// </summary>
    public enum HotkeyActionKind
    {
        RadioPttPrimary,
        RadioPttSecondary,
        RadioPowerToggle,
        RadioPowerOn,
        RadioPowerOff,
        RadioChannelSelect,
        RadioVolumeUp,
        RadioVolumeDown,
        RadioVolumeAxis,
        IcpRadioSelect,
        IcpChannelSelect,
        IcpEnter,
        IcpExit,
        SubtitlesToggle,
        SubtitlesOn,
        SubtitlesOff,
        TranscriptRecordToggle
    }

    /// <summary>
    /// Describes one bindable action along with the identifier persisted in settings.
    /// </summary>
    public sealed class HotkeyAction
    {
        public required string Id { get; init; }
        public required HotkeyActionKind Kind { get; init; }

        /// <summary>Heading the keybindings window groups this action under.</summary>
        public required string Group { get; init; }

        public required string DisplayName { get; init; }

        /// <summary>Zero-based radio index, or -1 when no single radio is targeted.</summary>
        public int RadioIndex { get; init; } = -1;

        /// <summary>One-based channel preset number, or 0 when unused.</summary>
        public int ChannelNumber { get; init; }

        /// <summary>True when this action takes an analog axis instead of a button.</summary>
        public bool IsAxis => Kind == HotkeyActionKind.RadioVolumeAxis;

        /// <summary>
        /// True for the two per-radio PTT slots. These live on the radio itself rather
        /// than in the hotkey tables, because holding them keys a transmission.
        /// </summary>
        public bool IsPtt => Kind is HotkeyActionKind.RadioPttPrimary or HotkeyActionKind.RadioPttSecondary;

        /// <summary>True when this action is driven by a momentary hotkey press.</summary>
        public bool IsHotkey => !IsAxis && !IsPtt;
    }

    /// <summary>
    /// Builds the bindable action list shown by the keybindings window. Action ids
    /// are index-based so renaming a radio or channel keeps existing bindings.
    /// </summary>
    public static class HotkeyActionCatalog
    {
        /// <summary>Percent points one volume hotkey press moves a radio's receive volume.</summary>
        public const int VolumeStepPercent = 5;

        public const string IcpGroup = "ICP panel";
        public const string IcpEnterId = "icp.enter";
        public const string IcpExitId = "icp.exit";

        public const string SubtitlesGroup = "Subtitles";
        public const string SubtitlesToggleId = "subtitles.toggle";
        public const string SubtitlesOnId = "subtitles.on";
        public const string SubtitlesOffId = "subtitles.off";
        public const string TranscriptRecordToggleId = "transcript.record";

        public static string RadioPttId(int radioIndex, PttSlot slot) =>
            $"radio.{radioIndex}.ptt.{(slot == PttSlot.Primary ? "a" : "b")}";

        public static string RadioPowerToggleId(int radioIndex) => $"radio.{radioIndex}.power.toggle";
        public static string RadioPowerOnId(int radioIndex) => $"radio.{radioIndex}.power.on";
        public static string RadioPowerOffId(int radioIndex) => $"radio.{radioIndex}.power.off";

        public static string RadioChannelId(int radioIndex, int channel) => $"radio.{radioIndex}.channel.{channel}";
        public static string RadioVolumeUpId(int radioIndex) => $"radio.{radioIndex}.volume.up";
        public static string RadioVolumeDownId(int radioIndex) => $"radio.{radioIndex}.volume.down";
        public static string RadioVolumeAxisId(int radioIndex) => $"radio.{radioIndex}.volume.axis";
        public static string IcpRadioId(int radioIndex) => $"icp.radio.{radioIndex}";
        public static string IcpChannelId(int channel) => $"icp.channel.{channel}";

        public static IReadOnlyList<HotkeyAction> Build(IReadOnlyList<RadioChannel> radios)
        {
            var actions = new List<HotkeyAction>();

            for (var index = 0; index < radios.Count; index++)
            {
                var radio = radios[index];
                var group = radio.DisplayName;

                // PTT leads each radio: it is the binding operators reach for first.
                actions.Add(new HotkeyAction
                {
                    Id = RadioPttId(index, PttSlot.Primary),
                    Kind = HotkeyActionKind.RadioPttPrimary,
                    Group = group,
                    DisplayName = "PTT A",
                    RadioIndex = index
                });
                actions.Add(new HotkeyAction
                {
                    Id = RadioPttId(index, PttSlot.Secondary),
                    Kind = HotkeyActionKind.RadioPttSecondary,
                    Group = group,
                    DisplayName = "PTT B",
                    RadioIndex = index
                });

                actions.Add(new HotkeyAction
                {
                    Id = RadioPowerToggleId(index),
                    Kind = HotkeyActionKind.RadioPowerToggle,
                    Group = group,
                    DisplayName = "Power toggle",
                    RadioIndex = index
                });
                actions.Add(new HotkeyAction
                {
                    Id = RadioPowerOnId(index),
                    Kind = HotkeyActionKind.RadioPowerOn,
                    Group = group,
                    DisplayName = "Power on",
                    RadioIndex = index
                });
                actions.Add(new HotkeyAction
                {
                    Id = RadioPowerOffId(index),
                    Kind = HotkeyActionKind.RadioPowerOff,
                    Group = group,
                    DisplayName = "Power off",
                    RadioIndex = index
                });

                for (var channel = 1; channel <= RadioChannel.PresetCount; channel++)
                {
                    actions.Add(new HotkeyAction
                    {
                        Id = RadioChannelId(index, channel),
                        Kind = HotkeyActionKind.RadioChannelSelect,
                        Group = group,
                        DisplayName = $"Channel {radio.GetChannelDisplayName(channel)}",
                        RadioIndex = index,
                        ChannelNumber = channel
                    });
                }

                actions.Add(new HotkeyAction
                {
                    Id = RadioVolumeUpId(index),
                    Kind = HotkeyActionKind.RadioVolumeUp,
                    Group = group,
                    DisplayName = $"Volume +{VolumeStepPercent}%",
                    RadioIndex = index
                });
                actions.Add(new HotkeyAction
                {
                    Id = RadioVolumeDownId(index),
                    Kind = HotkeyActionKind.RadioVolumeDown,
                    Group = group,
                    DisplayName = $"Volume -{VolumeStepPercent}%",
                    RadioIndex = index
                });
                actions.Add(new HotkeyAction
                {
                    Id = RadioVolumeAxisId(index),
                    Kind = HotkeyActionKind.RadioVolumeAxis,
                    Group = group,
                    DisplayName = "Volume axis",
                    RadioIndex = index
                });
            }

            for (var index = 0; index < radios.Count; index++)
            {
                actions.Add(new HotkeyAction
                {
                    Id = IcpRadioId(index),
                    Kind = HotkeyActionKind.IcpRadioSelect,
                    Group = IcpGroup,
                    DisplayName = $"Select {radios[index].DisplayName}",
                    RadioIndex = index
                });
            }

            for (var channel = 1; channel <= RadioChannel.PresetCount; channel++)
            {
                actions.Add(new HotkeyAction
                {
                    Id = IcpChannelId(channel),
                    Kind = HotkeyActionKind.IcpChannelSelect,
                    Group = IcpGroup,
                    DisplayName = $"Keypad {channel}",
                    ChannelNumber = channel
                });
            }

            actions.Add(new HotkeyAction
            {
                Id = IcpEnterId,
                Kind = HotkeyActionKind.IcpEnter,
                Group = IcpGroup,
                DisplayName = "ENTER"
            });
            actions.Add(new HotkeyAction
            {
                Id = IcpExitId,
                Kind = HotkeyActionKind.IcpExit,
                Group = IcpGroup,
                DisplayName = "EXIT"
            });

            // Bindable because switching subtitles on, or starting a recording before a
            // sortie, is exactly the kind of thing nobody wants to alt-tab out of a game
            // to do. Toggle plus explicit on and off, matching the radio power switch:
            // a toggle suits a spare key, while on and off suit a two-position HOTAS
            // switch that has to end up in a known state.
            actions.Add(new HotkeyAction
            {
                Id = SubtitlesToggleId,
                Kind = HotkeyActionKind.SubtitlesToggle,
                Group = SubtitlesGroup,
                DisplayName = "SUBTITLES TOGGLE"
            });
            actions.Add(new HotkeyAction
            {
                Id = SubtitlesOnId,
                Kind = HotkeyActionKind.SubtitlesOn,
                Group = SubtitlesGroup,
                DisplayName = "SUBTITLES ON"
            });
            actions.Add(new HotkeyAction
            {
                Id = SubtitlesOffId,
                Kind = HotkeyActionKind.SubtitlesOff,
                Group = SubtitlesGroup,
                DisplayName = "SUBTITLES OFF"
            });
            actions.Add(new HotkeyAction
            {
                Id = TranscriptRecordToggleId,
                Kind = HotkeyActionKind.TranscriptRecordToggle,
                Group = SubtitlesGroup,
                DisplayName = "RECORD COMMS"
            });

            return actions;
        }
    }
}
