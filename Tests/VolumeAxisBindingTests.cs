using System.Text.Json;
using System.Windows.Forms;
using RadioRelay.Client;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

public class VolumeAxisBindingTests
{
    private static readonly Guid Stick = new("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void Volume_axis_is_offered_once_per_radio_and_marked_as_an_axis_slot()
    {
        var radios = new List<RadioChannel> { new() { Name = "RADIO 1" }, new() { Name = "RADIO 2" } };
        var actions = HotkeyActionCatalog.Build(radios);

        var axisActions = actions.Where(action => action.IsAxis).ToArray();
        Assert.Equal(2, axisActions.Length);
        Assert.Equal(HotkeyActionCatalog.RadioVolumeAxisId(0), axisActions[0].Id);
        Assert.Equal(0, axisActions[0].RadioIndex);
        Assert.Equal(HotkeyActionCatalog.RadioVolumeAxisId(1), axisActions[1].Id);
        Assert.All(axisActions, action => Assert.Equal("Volume axis", action.DisplayName));
        // Step hotkeys stay available for operators without analog hardware.
        Assert.Contains(actions, action => action.Kind == HotkeyActionKind.RadioVolumeUp);
        Assert.Contains(actions, action => action.Kind == HotkeyActionKind.RadioVolumeDown);
    }

    [Fact]
    public void Axis_slots_are_only_the_volume_axis_actions()
    {
        var actions = HotkeyActionCatalog.Build([new RadioChannel { Name = "RADIO 1" }]);

        foreach (var action in actions)
            Assert.Equal(action.Kind == HotkeyActionKind.RadioVolumeAxis, action.IsAxis);
    }

    [Fact]
    public void Jitter_below_the_travel_threshold_does_not_claim_an_axis_slot()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeAxisId(0);
        AxisBinding? captured = null;

        input.StartAxisCapture(actionId, binding => captured = binding);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.50f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.55f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.48f);

        Assert.Null(captured);
        Assert.Null(input.GetAxisBinding(actionId));
    }

    [Fact]
    public void Moving_an_axis_upward_binds_it_without_inversion()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeAxisId(1);
        AxisBinding? captured = null;

        input.StartAxisCapture(actionId, binding => captured = binding);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Z, 0.20f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Z, 0.90f);

        Assert.NotNull(captured);
        Assert.Equal(JoystickAxis.Z, captured!.Axis);
        Assert.Equal(Stick, captured.DeviceGuid);
        Assert.False(captured.Inverted);
        Assert.Equal(0.9f, captured.ValueFor(0.9f), precision: 4);
    }

    [Fact]
    public void Moving_an_axis_downward_marks_that_end_as_maximum()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeAxisId(0);
        AxisBinding? captured = null;

        input.StartAxisCapture(actionId, binding => captured = binding);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.95f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.10f);

        Assert.NotNull(captured);
        Assert.True(captured!.Inverted);
        // The end the operator moved toward now reads as full volume.
        Assert.Equal(0.9f, captured.ValueFor(0.1f), precision: 4);
        Assert.Equal(0f, captured.ValueFor(1f), precision: 4);
    }

    [Fact]
    public void Capture_picks_the_axis_that_actually_moved()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeAxisId(2);
        AxisBinding? captured = null;

        input.StartAxisCapture(actionId, binding => captured = binding);
        // Baselines for several resting axes, then a deliberate sweep on one.
        input.HandleRawAxisForTest(Stick, JoystickAxis.X, 0.50f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Y, 0.50f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.RotationZ, 0.10f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.X, 0.52f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.RotationZ, 0.80f);

        Assert.NotNull(captured);
        Assert.Equal(JoystickAxis.RotationZ, captured!.Axis);
    }

    [Fact]
    public void Escape_during_axis_capture_clears_the_slot()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeAxisId(0);
        input.SetAxisBinding(actionId, new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider1 });
        var cleared = false;

        input.StartAxisCapture(actionId, binding => cleared = binding == null);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.Escape, pressed: true);

        Assert.True(cleared);
        Assert.Null(input.GetAxisBinding(actionId));
    }

    [Fact]
    public void Buttons_pressed_during_axis_capture_are_ignored()
    {
        using var input = new PttInputManager();
        var axisAction = HotkeyActionCatalog.RadioVolumeAxisId(0);
        var buttonAction = HotkeyActionCatalog.IcpEnterId;
        var triggered = new List<string>();
        input.ActionTriggered += id => triggered.Add(id);
        input.SetActionBinding(buttonAction, new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F5 });

        input.StartAxisCapture(axisAction, _ => { });
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F5, pressed: true);
        input.HandleRawInputForTest(PttBindingType.JoystickButton, Stick, 3, pressed: true);

        Assert.Empty(triggered);
        Assert.Null(input.GetAxisBinding(axisAction));
        // The capture is still listening for an axis.
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider2, 0.10f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider2, 0.80f);
        Assert.NotNull(input.GetAxisBinding(axisAction));
    }

    [Fact]
    public void Bound_axis_reports_its_action_value_on_every_move()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioVolumeAxisId(0);
        var seen = new List<(string Id, float Value)>();
        input.AxisActionChanged += (id, value) => seen.Add((id, value));
        input.SetAxisBinding(actionId, new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider1 });

        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.25f);
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.75f);
        // A different axis on the same device must not drive this action.
        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider2, 0.40f);
        // Nor the same axis on another device.
        input.HandleRawAxisForTest(Guid.NewGuid(), JoystickAxis.Slider1, 0.90f);

        Assert.Equal(2, seen.Count);
        Assert.All(seen, entry => Assert.Equal(actionId, entry.Id));
        Assert.Equal(0.25f, seen[0].Value, precision: 4);
        Assert.Equal(0.75f, seen[1].Value, precision: 4);
    }

    [Fact]
    public void One_axis_can_drive_more_than_one_radio_volume()
    {
        using var input = new PttInputManager();
        var first = HotkeyActionCatalog.RadioVolumeAxisId(0);
        var second = HotkeyActionCatalog.RadioVolumeAxisId(1);
        var seen = new List<string>();
        input.AxisActionChanged += (id, _) => seen.Add(id);
        input.SetAxisBinding(first, new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider1 });
        input.SetAxisBinding(second, new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider1 });

        input.HandleRawAxisForTest(Stick, JoystickAxis.Slider1, 0.60f);

        Assert.Equal(2, seen.Count);
        Assert.Contains(first, seen);
        Assert.Contains(second, seen);
    }

    [Fact]
    public void Axis_values_stay_inside_the_usable_range()
    {
        var upright = new AxisBinding { Axis = JoystickAxis.Slider1 };
        var inverted = new AxisBinding { Axis = JoystickAxis.Slider1, Inverted = true };

        Assert.Equal(0f, upright.ValueFor(-0.5f));
        Assert.Equal(1f, upright.ValueFor(1.5f));
        Assert.Equal(1f, inverted.ValueFor(-0.5f));
        Assert.Equal(0f, inverted.ValueFor(1.5f));
    }

    [Fact]
    public void Axis_short_name_shows_the_axis_and_its_direction()
    {
        Assert.Equal("Slider 1", new AxisBinding { Axis = JoystickAxis.Slider1 }.ShortName);
        Assert.Equal("Z rotation inv", new AxisBinding { Axis = JoystickAxis.RotationZ, Inverted = true }.ShortName);
    }

    [Fact]
    public void Axis_input_keys_separate_devices_axes_and_button_bindings()
    {
        var slider = new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider1 };
        var sameAxisInverted = new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider1, Inverted = true };
        var otherAxis = new AxisBinding { DeviceGuid = Stick, Axis = JoystickAxis.Slider2 };
        var otherDevice = new AxisBinding { DeviceGuid = Guid.NewGuid(), Axis = JoystickAxis.Slider1 };

        // Direction does not change which physical control is in use.
        Assert.Equal(slider.InputKey, sameAxisInverted.InputKey);
        Assert.NotEqual(slider.InputKey, otherAxis.InputKey);
        Assert.NotEqual(slider.InputKey, otherDevice.InputKey);
        Assert.NotEqual(
            slider.InputKey,
            new PttBinding { Type = PttBindingType.JoystickButton, DeviceGuid = Stick, ButtonIndex = 0 }.InputKey);
    }

    [Fact]
    public void Axis_bindings_round_trip_through_settings_but_stay_out_of_exports()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayAxisTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings
        {
            AxisBindings =
            [
                new()
                {
                    Action = HotkeyActionCatalog.RadioVolumeAxisId(2),
                    DeviceGuid = Stick,
                    Axis = JoystickAxis.RotationZ,
                    Inverted = true,
                    DisplayName = "Z rotation"
                }
            ]
        };

        var exportedPath = settings.ExportToDirectory(dir);
        using var document = JsonDocument.Parse(File.ReadAllText(exportedPath));
        Assert.False(document.RootElement.TryGetProperty("AxisBindings", out _));

        var localPath = Path.Combine(dir, "local.json");
        File.WriteAllText(localPath, JsonSerializer.Serialize(settings));
        var reloaded = AppSettings.ImportFromFile(localPath);

        var binding = Assert.Single(reloaded.AxisBindings);
        Assert.Equal("radio.2.volume.axis", binding.Action);
        Assert.Equal(Stick, binding.DeviceGuid);
        Assert.Equal(JoystickAxis.RotationZ, binding.Axis);
        Assert.True(binding.Inverted);
    }

    [Fact]
    public void Importing_a_profile_leaves_local_axis_bindings_alone()
    {
        var local = new AppSettings
        {
            AxisBindings =
            [
                new() { Action = HotkeyActionCatalog.RadioVolumeAxisId(0), Axis = JoystickAxis.Slider1 }
            ]
        };

        local.CopyFrom(new AppSettings());

        Assert.Single(local.AxisBindings);
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(0.5f, 150)]
    [InlineData(1f, 300)]
    public void Full_axis_travel_spans_the_whole_receive_volume_slider(float position, int expectedPercent)
    {
        // Mirrors MainForm.HandleAxisAction so the mapping stays pinned to the slider range.
        const int minimum = 0;
        var maximum = (int)(RadioChannel.MaxReceiveVolume * 100);
        var value = minimum + (int)Math.Round(Math.Clamp(position, 0f, 1f) * (maximum - minimum));

        Assert.Equal(expectedPercent, value);
    }
}
