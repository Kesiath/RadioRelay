using System.Text.Json;
using System.Windows.Forms;
using RadioRelay.Client;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

public class HotkeyBindingTests
{
    private static List<RadioChannel> ThreeRadios() =>
    [
        new() { Name = "RADIO 1" },
        new() { Name = "RADIO 2" },
        new() { Name = "RADIO 3" }
    ];

    [Fact]
    public void Catalog_covers_every_channel_volume_and_icp_button()
    {
        var actions = HotkeyActionCatalog.Build(ThreeRadios());

        Assert.Equal(
            3 * RadioChannel.PresetCount,
            actions.Count(action => action.Kind == HotkeyActionKind.RadioChannelSelect));
        Assert.Equal(3, actions.Count(action => action.Kind == HotkeyActionKind.RadioVolumeUp));
        Assert.Equal(3, actions.Count(action => action.Kind == HotkeyActionKind.RadioVolumeDown));
        Assert.Equal(3, actions.Count(action => action.Kind == HotkeyActionKind.RadioVolumeAxis));
        Assert.Equal(3, actions.Count(action => action.Kind == HotkeyActionKind.RadioPttPrimary));
        Assert.Equal(3, actions.Count(action => action.Kind == HotkeyActionKind.RadioPttSecondary));
        Assert.Equal(3, actions.Count(action => action.Kind == HotkeyActionKind.IcpRadioSelect));
        Assert.Equal(
            RadioChannel.PresetCount,
            actions.Count(action => action.Kind == HotkeyActionKind.IcpChannelSelect));
        Assert.Single(actions.Where(action => action.Kind == HotkeyActionKind.IcpEnter));
        Assert.Single(actions.Where(action => action.Kind == HotkeyActionKind.IcpExit));
        Assert.Equal(actions.Count, actions.Select(action => action.Id).Distinct().Count());
    }

    [Fact]
    public void Catalog_ids_survive_radio_and_channel_renames()
    {
        var radios = ThreeRadios();
        var before = HotkeyActionCatalog.Build(radios).Select(action => action.Id).ToArray();

        radios[0].LocalName = "Guard";
        radios[0].SetActiveChannelName("Tower");
        var after = HotkeyActionCatalog.Build(radios);

        Assert.Equal(before, after.Select(action => action.Id).ToArray());
        Assert.Equal("Guard", after[0].Group);
        Assert.Equal("Channel 1 — Tower", after.First(a => a.ChannelNumber == 1 && !a.IsPtt).DisplayName);
    }

    [Fact]
    public void Catalog_groups_radios_before_the_shared_icp_panel()
    {
        var groups = HotkeyActionCatalog.Build(ThreeRadios())
            .Select(action => action.Group)
            .Distinct()
            .ToArray();

        Assert.Equal(
            [
                "RADIO 1", "RADIO 2", "RADIO 3",
                HotkeyActionCatalog.IcpGroup, HotkeyActionCatalog.SubtitlesGroup
            ],
            groups);
    }

    // Toggle plus explicit on and off, matching the radio power switch: a toggle suits
    // a spare key, while on and off suit a two-position HOTAS switch that has to end up
    // in a known state regardless of how many times it is flipped.
    [Fact]
    public void Subtitles_can_be_bound_as_toggle_on_and_off()
    {
        var actions = HotkeyActionCatalog.Build(ThreeRadios());

        Assert.Single(actions.Where(a => a.Kind == HotkeyActionKind.SubtitlesToggle));
        Assert.Single(actions.Where(a => a.Kind == HotkeyActionKind.SubtitlesOn));
        Assert.Single(actions.Where(a => a.Kind == HotkeyActionKind.SubtitlesOff));
        Assert.Single(actions.Where(a => a.Kind == HotkeyActionKind.TranscriptRecordToggle));
    }

    [Fact]
    public void Subtitle_actions_share_one_group_and_have_distinct_ids()
    {
        var subtitleActions = HotkeyActionCatalog.Build(ThreeRadios())
            .Where(a => a.Group == HotkeyActionCatalog.SubtitlesGroup)
            .ToArray();

        Assert.Equal(4, subtitleActions.Length);
        Assert.Equal(
            subtitleActions.Length,
            subtitleActions.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(subtitleActions, a => Assert.False(string.IsNullOrWhiteSpace(a.DisplayName)));
    }

    // Ids are persisted in settings, so changing one silently drops a user's binding.
    [Fact]
    public void Subtitle_action_ids_are_stable()
    {
        var ids = HotkeyActionCatalog.Build(ThreeRadios())
            .Where(a => a.Group == HotkeyActionCatalog.SubtitlesGroup)
            .Select(a => a.Id)
            .ToArray();

        Assert.Equal(
            new[] { "subtitles.toggle", "subtitles.on", "subtitles.off", "transcript.record" },
            ids);
    }

    [Fact]
    public void Subtitle_actions_are_momentary_hotkeys_rather_than_ptt_or_axes()
    {
        var subtitleActions = HotkeyActionCatalog.Build(ThreeRadios())
            .Where(a => a.Group == HotkeyActionCatalog.SubtitlesGroup);

        Assert.All(subtitleActions, a =>
        {
            Assert.True(a.IsHotkey);
            Assert.False(a.IsPtt);
            Assert.False(a.IsAxis);
        });
    }

    [Fact]
    public void A_subtitle_action_can_be_bound_and_fires_once_per_press()
    {
        using var input = new PttInputManager();
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(
            HotkeyActionCatalog.SubtitlesOnId,
            new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F10 });

        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F10, pressed: true);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F10, pressed: true);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F10, pressed: false);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F10, pressed: true);

        Assert.Equal([HotkeyActionCatalog.SubtitlesOnId, HotkeyActionCatalog.SubtitlesOnId], triggered);
    }

    // A two-position HOTAS switch sends on and off from different physical positions.
    [Fact]
    public void Subtitles_on_and_off_can_be_bound_to_different_inputs()
    {
        using var input = new PttInputManager();
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(
            HotkeyActionCatalog.SubtitlesOnId,
            new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F10 });
        input.SetActionBinding(
            HotkeyActionCatalog.SubtitlesOffId,
            new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F11 });

        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F10, pressed: true);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F11, pressed: true);

        Assert.Equal(
            [HotkeyActionCatalog.SubtitlesOnId, HotkeyActionCatalog.SubtitlesOffId],
            triggered);
    }

    [Fact]
    public void Captured_action_binding_is_stored_and_reported()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioChannelId(0, 3);
        PttBinding? captured = null;

        input.StartActionCapture(actionId, binding => captured = binding);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F7, pressed: true);

        Assert.NotNull(captured);
        Assert.Equal(PttBindingType.Keyboard, captured!.Type);
        Assert.Equal((int)Keys.F7, captured.KeyCode);
        Assert.Equal(captured.KeyCode, input.GetActionBinding(actionId)!.KeyCode);
    }

    [Fact]
    public void Escape_during_action_capture_clears_the_binding()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.IcpEnterId;
        input.SetActionBinding(actionId, new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F8 });

        var cleared = false;
        input.StartActionCapture(actionId, binding => cleared = binding == null);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.Escape, pressed: true);

        Assert.True(cleared);
        Assert.Null(input.GetActionBinding(actionId));
    }

    [Fact]
    public void Bound_action_fires_once_per_press_and_ignores_key_repeat()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeUpId(1);
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(actionId, new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F9 });

        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F9, pressed: true);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F9, pressed: true);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F9, pressed: false);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F9, pressed: true);

        Assert.Equal([actionId, actionId], triggered);
    }

    [Fact]
    public void Freshly_bound_input_does_not_fire_while_still_held()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.IcpChannelId(4);
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);

        input.StartActionCapture(actionId, _ => { });
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F6, pressed: true);
        // Key repeat while the operator still holds the newly bound key.
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F6, pressed: true);

        Assert.Empty(triggered);

        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F6, pressed: false);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F6, pressed: true);

        Assert.Equal([actionId], triggered);
    }

    [Fact]
    public void One_input_can_drive_several_actions()
    {
        using var input = new PttInputManager();
        var first = HotkeyActionCatalog.RadioChannelId(0, 1);
        var second = HotkeyActionCatalog.IcpChannelId(1);
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(first, new PttBinding { Type = PttBindingType.MouseButton, ButtonIndex = MousePttButtons.XButton2 });
        input.SetActionBinding(second, new PttBinding { Type = PttBindingType.MouseButton, ButtonIndex = MousePttButtons.XButton2 });

        input.HandleRawInputForTest(PttBindingType.MouseButton, Guid.Empty, MousePttButtons.XButton2, pressed: true);

        Assert.Equal(2, triggered.Count);
        Assert.Contains(first, triggered);
        Assert.Contains(second, triggered);
    }

    [Fact]
    public void Action_bindings_do_not_trigger_while_a_capture_is_pending()
    {
        using var input = new PttInputManager();
        var bound = HotkeyActionCatalog.IcpExitId;
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(bound, new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F5 });

        input.StartActionCapture(HotkeyActionCatalog.IcpEnterId, _ => { });
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F5, pressed: true);

        Assert.Empty(triggered);
        Assert.Equal((int)Keys.F5, input.GetActionBinding(HotkeyActionCatalog.IcpEnterId)!.KeyCode);
    }

    [Fact]
    public void Joystick_bindings_only_match_their_own_device()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeDownId(2);
        var stick = Guid.NewGuid();
        var otherStick = Guid.NewGuid();
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(actionId, new PttBinding
        {
            Type = PttBindingType.JoystickButton,
            DeviceGuid = stick,
            ButtonIndex = 5
        });

        input.HandleRawInputForTest(PttBindingType.JoystickButton, otherStick, 5, pressed: true);
        Assert.Empty(triggered);

        input.HandleRawInputForTest(PttBindingType.JoystickButton, stick, 5, pressed: true);
        Assert.Equal([actionId], triggered);
    }

    [Fact]
    public void Action_bindings_round_trip_through_settings_but_stay_out_of_exports()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayHotkeyTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings
        {
            ActionBindings =
            [
                new()
                {
                    Action = HotkeyActionCatalog.RadioChannelId(1, 4),
                    Binding = new PttSlotSettings
                    {
                        Type = PttBindingType.Keyboard,
                        KeyCode = (int)Keys.F4,
                        DisplayName = "Keyboard: F4"
                    }
                }
            ]
        };

        var exportedPath = settings.ExportToDirectory(dir);
        using var document = JsonDocument.Parse(File.ReadAllText(exportedPath));
        Assert.False(document.RootElement.TryGetProperty("ActionBindings", out _));

        var localPath = Path.Combine(dir, "local.json");
        File.WriteAllText(localPath, JsonSerializer.Serialize(settings));
        var reloaded = AppSettings.ImportFromFile(localPath);

        var binding = Assert.Single(reloaded.ActionBindings);
        Assert.Equal("radio.1.channel.4", binding.Action);
        Assert.Equal(PttBindingType.Keyboard, binding.Binding.Type);
        Assert.Equal((int)Keys.F4, binding.Binding.KeyCode);
    }

    [Fact]
    public void Importing_a_profile_leaves_local_hotkeys_alone()
    {
        var local = new AppSettings
        {
            ActionBindings =
            [
                new()
                {
                    Action = HotkeyActionCatalog.IcpEnterId,
                    Binding = new PttSlotSettings { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.Enter }
                }
            ]
        };

        local.CopyFrom(new AppSettings());

        var binding = Assert.Single(local.ActionBindings);
        Assert.Equal(HotkeyActionCatalog.IcpEnterId, binding.Action);
    }

    [Theory]
    [InlineData(PttBindingType.Keyboard, (int)Keys.F10, "Key F10")]
    [InlineData(PttBindingType.MouseButton, MousePttButtons.XButton1, "Mouse 4")]
    [InlineData(PttBindingType.JoystickButton, 2, "Joy 3")]
    public void Short_names_stay_narrow_enough_for_a_binding_slot(PttBindingType type, int code, string expected)
    {
        var binding = new PttBinding
        {
            Type = type,
            KeyCode = type == PttBindingType.Keyboard ? code : 0,
            ButtonIndex = type == PttBindingType.Keyboard ? 0 : code
        };

        Assert.Equal(expected, binding.ShortName);
    }

    [Fact]
    public void Input_keys_identify_the_physical_control_behind_a_binding()
    {
        var stick = Guid.NewGuid();
        var keyboard = new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.A };
        var sameKeyboard = new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.A, DisplayName = "other" };
        var mouse = new PttBinding { Type = PttBindingType.MouseButton, ButtonIndex = MousePttButtons.XButton1 };
        var joystick = new PttBinding { Type = PttBindingType.JoystickButton, DeviceGuid = stick, ButtonIndex = 1 };
        var otherJoystick = new PttBinding { Type = PttBindingType.JoystickButton, DeviceGuid = Guid.NewGuid(), ButtonIndex = 1 };

        Assert.Equal(keyboard.InputKey, sameKeyboard.InputKey);
        Assert.NotEqual(keyboard.InputKey, mouse.InputKey);
        Assert.NotEqual(joystick.InputKey, otherJoystick.InputKey);
    }
}
