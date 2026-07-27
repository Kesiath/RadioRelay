using System.Windows.Forms;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

public class PttSlotCatalogTests
{
    private static List<RadioChannel> TwoRadios() =>
    [
        new() { Name = "RADIO 1" },
        new() { Name = "RADIO 2" }
    ];

    [Fact]
    public void Each_radio_offers_both_ptt_slots_ahead_of_its_other_actions()
    {
        var actions = HotkeyActionCatalog.Build(TwoRadios());

        var firstRadio = actions.Where(action => action.RadioIndex == 0 && action.Group == "RADIO 1").ToArray();
        Assert.Equal("PTT A", firstRadio[0].DisplayName);
        Assert.Equal("PTT B", firstRadio[1].DisplayName);
        Assert.Equal(HotkeyActionKind.RadioPttPrimary, firstRadio[0].Kind);
        Assert.Equal(HotkeyActionKind.RadioPttSecondary, firstRadio[1].Kind);
        Assert.Equal("radio.0.ptt.a", firstRadio[0].Id);
        Assert.Equal("radio.0.ptt.b", firstRadio[1].Id);
        Assert.Equal("radio.1.ptt.a", HotkeyActionCatalog.RadioPttId(1, PttSlot.Primary));
        Assert.Equal("radio.1.ptt.b", HotkeyActionCatalog.RadioPttId(1, PttSlot.Secondary));
    }

    [Fact]
    public void Action_kinds_are_classified_into_exactly_one_binding_table()
    {
        var actions = HotkeyActionCatalog.Build(TwoRadios());

        foreach (var action in actions)
        {
            // Each slot routes to PTT, axis, or hotkey storage - never more than one.
            var flags = new[] { action.IsPtt, action.IsAxis, action.IsHotkey }.Count(set => set);
            Assert.Equal(1, flags);
        }

        Assert.All(
            actions.Where(action => action.IsPtt),
            action => Assert.InRange(action.RadioIndex, 0, 1));
    }

    [Fact]
    public void Ptt_slots_are_not_hotkey_actions_so_they_stay_out_of_the_hotkey_table()
    {
        var actions = HotkeyActionCatalog.Build(TwoRadios());
        var ptt = actions.Where(action => action.IsPtt).ToArray();

        Assert.Equal(4, ptt.Length);
        Assert.All(ptt, action => Assert.False(action.IsHotkey));
        Assert.All(ptt, action => Assert.False(action.IsAxis));
    }

    [Fact]
    public void Ptt_capture_through_the_catalog_id_updates_the_radios_own_binding()
    {
        using var input = new PttInputManager();
        var radios = TwoRadios();
        var actions = HotkeyActionCatalog.Build(radios);
        var pttB = actions.Single(action =>
            action.RadioIndex == 1 && action.Kind == HotkeyActionKind.RadioPttSecondary);

        // Mirrors how KeybindingsForm routes an IsPtt slot.
        PttBinding? captured = null;
        input.StartCapture(radios[pttB.RadioIndex], PttSlot.Secondary, binding => captured = binding);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F12, pressed: true);

        Assert.NotNull(captured);
        Assert.Same(captured, input.GetBinding(radios[1], PttSlot.Secondary));
        // The hotkey table must stay untouched by a PTT binding.
        Assert.Null(input.GetActionBinding(pttB.Id));
        Assert.Empty(input.GetActionBindings());
    }

    [Fact]
    public void Ptt_bindings_still_key_transmissions_after_being_set_by_id()
    {
        using var input = new PttInputManager();
        var radios = TwoRadios();
        var events = new List<string>();
        input.PttDown += channel => events.Add($"down:{channel.Name}");
        input.PttUp += channel => events.Add($"up:{channel.Name}");

        input.SetBinding(radios[0], PttSlot.Primary, new PttBinding
        {
            Type = PttBindingType.Keyboard,
            KeyCode = (int)Keys.F11,
            DisplayName = "Keyboard: F11"
        });

        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F11, pressed: true);
        input.HandleRawInputForTest(PttBindingType.Keyboard, Guid.Empty, (int)Keys.F11, pressed: false);

        Assert.Equal(["down:RADIO 1", "up:RADIO 1"], events);
    }

    [Fact]
    public void A_shared_input_is_detectable_across_ptt_and_hotkey_slots()
    {
        var shared = new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F9 };
        var channelHotkey = new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F9 };
        var different = new PttBinding { Type = PttBindingType.Keyboard, KeyCode = (int)Keys.F8 };

        // KeybindingsForm highlights conflicts by comparing InputKey across all slot kinds.
        Assert.Equal(shared.InputKey, channelHotkey.InputKey);
        Assert.NotEqual(shared.InputKey, different.InputKey);
    }

    [Fact]
    public void Radio_groups_hold_ptt_power_channel_and_volume_slots_together()
    {
        var actions = HotkeyActionCatalog.Build(TwoRadios());
        var group = actions.Where(action => action.Group == "RADIO 2").ToArray();

        // 2 PTT + power toggle/on/off + 9 channels + volume up/down/axis.
        Assert.Equal(2 + 3 + RadioChannel.PresetCount + 3, group.Length);
        Assert.All(group, action => Assert.Equal(1, action.RadioIndex));
    }
}
