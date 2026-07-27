using System.Text.Json;
using System.Windows.Forms;
using RadioRelay.Client;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

public class ModifierBindingTests
{
    private const int VkLeftControl = 0xA2;
    private const int VkRightControl = 0xA3;
    private const int VkLeftShift = 0xA0;
    private const int VkLeftAlt = 0xA4;

    private static PttInputManager ManagerHolding(PttModifiers held) =>
        new() { ModifierProbe = () => held };

    private static void Key(PttInputManager input, int code, bool pressed) =>
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, code, pressed);

    [Fact]
    public void Left_and_right_modifier_keys_map_to_the_same_modifier()
    {
        Assert.Equal(PttModifiers.Control, KeyboardModifiers.ForKey(VkLeftControl));
        Assert.Equal(PttModifiers.Control, KeyboardModifiers.ForKey(VkRightControl));
        Assert.Equal(PttModifiers.Control, KeyboardModifiers.ForKey(0x11));
        Assert.Equal(PttModifiers.Shift, KeyboardModifiers.ForKey(VkLeftShift));
        Assert.Equal(PttModifiers.Alt, KeyboardModifiers.ForKey(VkLeftAlt));
        Assert.Equal(PttModifiers.None, KeyboardModifiers.ForKey((int)Keys.A));

        Assert.True(KeyboardModifiers.IsModifierKey(VkLeftControl));
        Assert.False(KeyboardModifiers.IsModifierKey((int)Keys.A));
    }

    [Fact]
    public void Combinations_always_read_in_the_same_order()
    {
        Assert.Equal("", KeyboardModifiers.Describe(PttModifiers.None));
        Assert.Equal("Ctrl+", KeyboardModifiers.Describe(PttModifiers.Control));
        Assert.Equal(
            "Ctrl+Alt+Shift+",
            KeyboardModifiers.Describe(PttModifiers.Shift | PttModifiers.Control | PttModifiers.Alt));
        Assert.Equal("Ctrl+F5", KeyboardModifiers.DescribeCombination(PttModifiers.Control, (int)Keys.F5));
        Assert.Equal("F5", KeyboardModifiers.DescribeCombination(PttModifiers.None, (int)Keys.F5));
    }

    [Fact]
    public void Holding_a_modifier_then_pressing_a_key_binds_the_combination()
    {
        using var input = ManagerHolding(PttModifiers.Control);
        PttBinding? captured = null;

        input.StartActionCapture(HotkeyActionCatalog.IcpEnterId, b => captured = b);
        Key(input, VkLeftControl, pressed: true);
        Assert.Null(captured); // The modifier alone must not claim the slot.
        Key(input, (int)Keys.A, pressed: true);

        Assert.NotNull(captured);
        Assert.Equal(PttModifiers.Control, captured!.Modifiers);
        Assert.Equal((int)Keys.A, captured.KeyCode);
        Assert.Equal("Keyboard: Ctrl+A", captured.DisplayName);
        Assert.Equal("Key Ctrl+A", captured.ShortName);
    }

    [Fact]
    public void Several_modifiers_can_qualify_one_key()
    {
        using var input = ManagerHolding(PttModifiers.Control | PttModifiers.Shift | PttModifiers.Alt);
        PttBinding? captured = null;

        input.StartActionCapture(HotkeyActionCatalog.IcpExitId, b => captured = b);
        Key(input, VkLeftControl, pressed: true);
        Key(input, VkLeftAlt, pressed: true);
        Key(input, VkLeftShift, pressed: true);
        Key(input, (int)Keys.D4, pressed: true);

        Assert.NotNull(captured);
        Assert.Equal(PttModifiers.Control | PttModifiers.Alt | PttModifiers.Shift, captured!.Modifiers);
        Assert.Equal("Key Ctrl+Alt+Shift+D4", captured.ShortName);
    }

    [Fact]
    public void A_modifier_pressed_and_released_alone_still_binds_by_itself()
    {
        // PTT on a bare Ctrl or Shift stays possible; it now commits on release.
        using var input = ManagerHolding(PttModifiers.Control);
        var radio = new RadioChannel { Name = "RADIO 1" };
        PttBinding? captured = null;

        input.StartCapture(radio, PttSlot.Primary, b => captured = b);
        Key(input, VkLeftControl, pressed: true);
        Assert.Null(captured);
        Key(input, VkLeftControl, pressed: false);

        Assert.NotNull(captured);
        Assert.Equal(VkLeftControl, captured!.KeyCode);
        Assert.Equal(PttModifiers.None, captured.Modifiers);
        Assert.Same(captured, input.GetBinding(radio, PttSlot.Primary));
    }

    [Fact]
    public void Releasing_one_of_several_held_modifiers_keeps_the_capture_listening()
    {
        using var input = ManagerHolding(PttModifiers.Control);
        PttBinding? captured = null;

        input.StartActionCapture(HotkeyActionCatalog.IcpEnterId, b => captured = b);
        Key(input, VkLeftControl, pressed: true);
        Key(input, VkLeftShift, pressed: true);
        // Letting go of Shift must not bind bare Shift while Ctrl is still held.
        Key(input, VkLeftShift, pressed: false);
        Assert.Null(captured);

        Key(input, (int)Keys.B, pressed: true);
        Assert.NotNull(captured);
        Assert.Equal(PttModifiers.Control, captured!.Modifiers);
    }

    [Fact]
    public void Escape_still_clears_a_slot_during_capture()
    {
        using var input = ManagerHolding(PttModifiers.Control);
        var actionId = HotkeyActionCatalog.IcpEnterId;
        input.SetActionBinding(actionId, new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F8 });
        var cleared = false;

        input.StartActionCapture(actionId, b => cleared = b == null);
        Key(input, (int)Keys.Escape, pressed: true);

        Assert.True(cleared);
        Assert.Null(input.GetActionBinding(actionId));
    }

    [Fact]
    public void A_combination_fires_only_while_its_modifiers_are_held()
    {
        var held = PttModifiers.None;
        using var input = new PttInputManager { ModifierProbe = () => held };
        var actionId = HotkeyActionCatalog.RadioChannelId(0, 1);
        var fired = new List<string>();
        input.ActionTriggered += id => fired.Add(id);
        input.SetActionBinding(actionId, new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.D1,
            Modifiers = PttModifiers.Control
        });

        // Without Ctrl the bare key must not trigger the combination.
        Key(input, (int)Keys.D1, pressed: true);
        Key(input, (int)Keys.D1, pressed: false);
        Assert.Empty(fired);

        held = PttModifiers.Control;
        Key(input, (int)Keys.D1, pressed: true);
        Key(input, (int)Keys.D1, pressed: false);
        Assert.Equal([actionId], fired);
    }

    [Fact]
    public void An_unmodified_binding_does_not_fire_while_a_modifier_is_held()
    {
        // Exact matching is what lets 1 and Ctrl+1 drive different actions.
        var held = PttModifiers.Control;
        using var input = new PttInputManager { ModifierProbe = () => held };
        var plain = HotkeyActionCatalog.RadioChannelId(0, 1);
        var combo = HotkeyActionCatalog.RadioChannelId(1, 1);
        var fired = new List<string>();
        input.ActionTriggered += id => fired.Add(id);
        input.SetActionBinding(plain, new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.D1 });
        input.SetActionBinding(combo, new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.D1,
            Modifiers = PttModifiers.Control
        });

        Key(input, (int)Keys.D1, pressed: true);
        Assert.Equal([combo], fired);

        Key(input, (int)Keys.D1, pressed: false);
        held = PttModifiers.None;
        Key(input, (int)Keys.D1, pressed: true);
        Assert.Equal([combo, plain], fired);
    }

    [Fact]
    public void Releasing_a_combination_ends_transmission_even_if_the_modifier_went_first()
    {
        // Letting go of Ctrl before the key must never leave a radio keyed.
        var held = PttModifiers.Control;
        using var input = new PttInputManager { ModifierProbe = () => held };
        var radio = new RadioChannel { Name = "RADIO 1" };
        var events = new List<string>();
        input.PttDown += c => events.Add($"down:{c.Name}");
        input.PttUp += c => events.Add($"up:{c.Name}");
        input.SetBinding(radio, PttSlot.Primary, new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.T,
            Modifiers = PttModifiers.Control
        });

        Key(input, (int)Keys.T, pressed: true);
        Assert.Equal(["down:RADIO 1"], events);

        // Ctrl released first, then the key.
        held = PttModifiers.None;
        Key(input, VkLeftControl, pressed: false);
        Key(input, (int)Keys.T, pressed: false);

        Assert.Equal(["down:RADIO 1", "up:RADIO 1"], events);
    }

    [Fact]
    public void Taking_a_modifier_mid_transmission_does_not_drop_it()
    {
        var held = PttModifiers.None;
        using var input = new PttInputManager { ModifierProbe = () => held };
        var radio = new RadioChannel { Name = "RADIO 1" };
        var events = new List<string>();
        input.PttDown += c => events.Add("down");
        input.PttUp += c => events.Add("up");
        input.SetBinding(radio, PttSlot.Primary, new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.T
        });

        Key(input, (int)Keys.T, pressed: true);
        // Sprinting with Shift while already talking must not cut the transmission.
        held = PttModifiers.Shift;
        Key(input, VkLeftShift, pressed: true);
        Assert.Equal(["down"], events);

        Key(input, (int)Keys.T, pressed: false);
        Assert.Equal(["down", "up"], events);
    }

    [Fact]
    public void A_binding_on_a_bare_modifier_ignores_modifier_state()
    {
        // Ctrl is the binding, so Ctrl being held cannot disqualify it.
        using var input = ManagerHolding(PttModifiers.Control);
        var radio = new RadioChannel { Name = "RADIO 1" };
        var events = new List<string>();
        input.PttDown += _ => events.Add("down");
        input.PttUp += _ => events.Add("up");
        input.SetBinding(radio, PttSlot.Primary, new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = VkLeftControl
        });

        Key(input, VkLeftControl, pressed: true);
        Key(input, VkLeftControl, pressed: false);

        Assert.Equal(["down", "up"], events);
    }

    [Fact]
    public void Mouse_and_joystick_bindings_are_unaffected_by_held_modifiers()
    {
        using var input = ManagerHolding(PttModifiers.Control | PttModifiers.Shift);
        var stick = Guid.NewGuid();
        var fired = new List<string>();
        input.ActionTriggered += id => fired.Add(id);
        var mouseAction = HotkeyActionCatalog.IcpEnterId;
        var joyAction = HotkeyActionCatalog.IcpExitId;
        input.SetActionBinding(mouseAction, new PttBinding
        {
            Type = PttBindingType.MouseButton,
            ButtonIndex = MousePttButtons.XButton1
        });
        input.SetActionBinding(joyAction, new PttBinding
        {
            Type = PttBindingType.JoystickButton,
            DeviceGuid = stick,
            ButtonIndex = 2
        });

        input.HandleRawInputForTest(PttBindingType.MouseButton, Guid.Empty, MousePttButtons.XButton1, true);
        input.HandleRawInputForTest(PttBindingType.JoystickButton, stick, 2, true);

        Assert.Equal(2, fired.Count);
        Assert.Contains(mouseAction, fired);
        Assert.Contains(joyAction, fired);
    }

    [Fact]
    public void Modifiers_are_part_of_a_bindings_identity()
    {
        var plain = new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.A };
        var ctrl = new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.A,
            Modifiers = PttModifiers.Control
        };
        var ctrlAgain = new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.A,
            Modifiers = PttModifiers.Control
        };

        // The keybindings window highlights shared inputs by comparing these.
        Assert.NotEqual(plain.InputKey, ctrl.InputKey);
        Assert.Equal(ctrl.InputKey, ctrlAgain.InputKey);
    }

    [Fact]
    public void Modifiers_survive_a_settings_round_trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayModifierTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings
        {
            ActionBindings =
            [
                new()
                {
                    Action = HotkeyActionCatalog.RadioChannelId(0, 3),
                    Binding = new PttSlotSettings
                    {
                        Type = PttBindingType.Keyboard,
                        KeyCode = (int)Keys.D3,
                        Modifiers = PttModifiers.Control | PttModifiers.Shift,
                        DisplayName = "Keyboard: Ctrl+Shift+D3"
                    }
                }
            ]
        };

        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, JsonSerializer.Serialize(settings));
        var reloaded = AppSettings.ImportFromFile(path);

        var binding = Assert.Single(reloaded.ActionBindings);
        Assert.Equal(PttModifiers.Control | PttModifiers.Shift, binding.Binding.Modifiers);
    }

    [Fact]
    public void Bindings_saved_before_combinations_load_with_no_modifiers()
    {
        const string legacy = """
        {
          "Radios": [
            {
              "Name": "RADIO 1",
              "PttPrimary": { "Type": 0, "KeyCode": 20, "DisplayName": "Keyboard: Caps Lock" }
            }
          ]
        }
        """;
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayLegacyModifierTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, legacy);

        var loaded = AppSettings.ImportFromFile(path);

        var radio = Assert.Single(loaded.Radios);
        Assert.Equal(PttModifiers.None, radio.PttPrimary.Modifiers);
        Assert.Equal(20, radio.PttPrimary.KeyCode);
    }

    [Fact]
    public void Compact_names_keep_showing_the_combination()
    {
        var binding = new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.F10,
            Modifiers = PttModifiers.Alt,
            DisplayName = "Keyboard: Alt+F10"
        };

        Assert.Equal("Key Alt+F10", MainForm.CompactIcpBindingName(binding));
        Assert.Equal("Alt+F10", MainForm.CompactPttDisplayName(binding.DisplayName));
    }
}
