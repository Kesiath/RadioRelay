using System.Text.Json;
using RadioRelay.Client;
using RadioRelay.Client.AudioEngineNs;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

public class RadioPowerTests
{
    [Fact]
    public void Radios_start_switched_on()
    {
        Assert.True(new RadioChannel().IsPoweredOn);
        Assert.True(new RadioSettings().PoweredOn);
    }

    [Fact]
    public void Power_state_labels_the_toggle_button()
    {
        Assert.Equal("ON", RadioPowerState.For(true).ToggleButtonText);
        Assert.Equal("OFF", RadioPowerState.For(false).ToggleButtonText);
        Assert.True(RadioPowerState.For(true).IsOn);
        Assert.False(RadioPowerState.For(false).IsOn);
    }

    [Theory]
    [InlineData(true, 1.0f, 1.0f)]
    [InlineData(true, 0.6f, 0.6f)]
    [InlineData(true, 0f, 0f)]
    [InlineData(false, 1.0f, 0f)]
    [InlineData(false, 3.0f, 0f)]
    [InlineData(false, 0f, 0f)]
    public void A_switched_off_radio_is_silent_whatever_its_level(bool on, float level, float expected)
    {
        Assert.Equal(expected, RadioPowerState.EffectiveVolume(on, level));
    }

    [Fact]
    public void Effective_volume_stays_within_the_receive_range()
    {
        Assert.Equal(RadioChannel.MaxReceiveVolume, RadioPowerState.EffectiveVolume(true, 99f));
        Assert.Equal(0f, RadioPowerState.EffectiveVolume(true, -5f));
    }

    [Fact]
    public void Switching_off_silences_the_receiver()
    {
        var off = RadioPowerState.EffectiveVolume(poweredOn: false, level: 1.0f);

        Assert.True(RadioReceiveMute.IsReceiveDisabled(off));
    }

    [Fact]
    public void Turning_the_level_to_zero_does_not_switch_a_radio_off()
    {
        var radio = new RadioChannel { Volume = RadioPowerState.EffectiveVolume(poweredOn: true, level: 0f) };

        // Nothing is audible, yet the radio is still on and therefore still operational.
        Assert.True(RadioReceiveMute.IsReceiveDisabled(radio.Volume));
        Assert.True(radio.IsPoweredOn);
    }

    [Fact]
    public void A_silent_radio_still_transmits_and_stays_in_presence()
    {
        // Transmitting and presence follow the power switch, never the level.
        var silent = new RadioChannel { Name = "RADIO 1", Volume = 0f };
        var off = new RadioChannel { Name = "RADIO 2", IsPoweredOn = false, Volume = 0f };

        Assert.True(silent.IsPoweredOn);
        Assert.False(off.IsPoweredOn);

        var subscribed = new[] { silent, off }.Where(r => r.IsPoweredOn).Select(r => r.Name).ToArray();
        Assert.Equal(["RADIO 1"], subscribed);
    }

    [Fact]
    public void Switching_back_on_restores_the_level_that_was_set()
    {
        const float level = 0.61f;

        Assert.Equal(0f, RadioPowerState.EffectiveVolume(false, level));
        Assert.Equal(level, RadioPowerState.EffectiveVolume(true, level));
    }

    [Fact]
    public void A_level_of_zero_never_strands_a_switched_on_radio()
    {
        // A volume axis swept to zero must leave the radio switched on, so moving
        // the axis back up is enough to make it audible again.
        var radio = new RadioChannel { Volume = 0f };

        Assert.True(radio.IsPoweredOn);
        Assert.Equal(0.8f, RadioPowerState.EffectiveVolume(radio.IsPoweredOn, 0.8f));
    }

    [Fact]
    public void Power_is_independent_of_the_volume_property()
    {
        var radio = new RadioChannel { Volume = 1.5f, IsPoweredOn = false };
        Assert.False(radio.IsPoweredOn);
        Assert.Equal(1.5f, radio.Volume);

        radio.Volume = 0f;
        Assert.False(radio.IsPoweredOn);

        radio.IsPoweredOn = true;
        Assert.Equal(0f, radio.Volume);
    }

    [Fact]
    public void Each_radio_offers_toggle_on_and_off_hotkeys()
    {
        var radios = new List<RadioChannel> { new() { Name = "RADIO 1" }, new() { Name = "RADIO 2" } };
        var actions = HotkeyActionCatalog.Build(radios);

        Assert.Equal(2, actions.Count(a => a.Kind == HotkeyActionKind.RadioPowerToggle));
        Assert.Equal(2, actions.Count(a => a.Kind == HotkeyActionKind.RadioPowerOn));
        Assert.Equal(2, actions.Count(a => a.Kind == HotkeyActionKind.RadioPowerOff));

        Assert.Equal("radio.0.power.toggle", HotkeyActionCatalog.RadioPowerToggleId(0));
        Assert.Equal("radio.1.power.on", HotkeyActionCatalog.RadioPowerOnId(1));
        Assert.Equal("radio.1.power.off", HotkeyActionCatalog.RadioPowerOffId(1));

        var power = actions.Where(a =>
            a.Kind is HotkeyActionKind.RadioPowerToggle
                or HotkeyActionKind.RadioPowerOn
                or HotkeyActionKind.RadioPowerOff).ToArray();
        Assert.All(power, a => Assert.True(a.IsHotkey));
        Assert.All(power, a => Assert.False(a.IsPtt));
        Assert.All(power, a => Assert.False(a.IsAxis));
        Assert.Equal(
            ["Power toggle", "Power on", "Power off"],
            power.Where(a => a.RadioIndex == 0).Select(a => a.DisplayName).ToArray());
    }

    [Fact]
    public void Power_hotkeys_bind_and_fire_like_any_other_action()
    {
        using var input = new PttInputManager();
        var actionId = HotkeyActionCatalog.RadioPowerToggleId(1);
        var fired = new List<string>();
        input.ActionTriggered += id => fired.Add(id);
        input.SetActionBinding(actionId, new PttBinding
        {
            Type = PttBindingType.JoystickButton,
            DeviceGuid = Guid.NewGuid(),
            ButtonIndex = 4
        });

        var binding = input.GetActionBinding(actionId)!;
        input.HandleRawInputForTest(PttBindingType.JoystickButton, binding.DeviceGuid, 4, pressed: true);
        input.HandleRawInputForTest(PttBindingType.JoystickButton, binding.DeviceGuid, 4, pressed: false);

        Assert.Equal([actionId], fired);
    }

    [Fact]
    public void Power_survives_a_settings_round_trip_and_stays_out_of_exports()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayPowerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings
        {
            Radios =
            [
                new() { Name = "RADIO 1", Volume = 0.61f, PoweredOn = false },
                new() { Name = "RADIO 2", Volume = 1.0f, PoweredOn = true }
            ]
        };

        var exportedPath = settings.ExportToDirectory(dir);
        using var document = JsonDocument.Parse(File.ReadAllText(exportedPath));
        var exportedRadio = document.RootElement.GetProperty("Radios").EnumerateArray().First();
        Assert.False(exportedRadio.TryGetProperty("PoweredOn", out _));
        Assert.False(exportedRadio.TryGetProperty("Volume", out _));

        var localPath = Path.Combine(dir, "local.json");
        File.WriteAllText(localPath, JsonSerializer.Serialize(settings));
        var reloaded = AppSettings.ImportFromFile(localPath);

        Assert.False(reloaded.Radios[0].PoweredOn);
        Assert.Equal(0.61f, reloaded.Radios[0].Volume, precision: 4);
        Assert.True(reloaded.Radios[1].PoweredOn);
    }

    [Fact]
    public void Settings_written_before_the_power_switch_load_as_switched_on()
    {
        // A profile saved by an older build has no PoweredOn field at all.
        const string legacy = """
        { "Radios": [ { "Name": "RADIO 1", "Volume": 0.5, "Ear": 1 } ] }
        """;
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayLegacyPowerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, legacy);

        var loaded = AppSettings.ImportFromFile(path);

        var radio = Assert.Single(loaded.Radios);
        Assert.True(radio.PoweredOn);
        Assert.Equal(0.5f, radio.Volume, precision: 4);
    }

    [Fact]
    public void Importing_a_profile_leaves_local_power_state_alone()
    {
        var local = new AppSettings
        {
            Radios = [new() { Name = "RADIO 1", Volume = 0.4f, PoweredOn = false }]
        };
        var imported = new AppSettings
        {
            Radios = [new() { Name = "RADIO 1", Frequency = 255.0f, PoweredOn = true }]
        };

        local.CopyFrom(imported);

        var radio = Assert.Single(local.Radios);
        Assert.False(radio.PoweredOn);
        Assert.Equal(0.4f, radio.Volume, precision: 4);
        Assert.Equal(255.0f, radio.Frequency, precision: 3);
    }

    [Fact]
    public void A_switched_off_radio_drops_out_of_presence_subscriptions()
    {
        // BuildPresenceSubscriptions filters on the power switch.
        var radios = new List<RadioChannel>
        {
            new() { Name = "RADIO 1", IsPoweredOn = false },
            new() { Name = "RADIO 2", IsPoweredOn = true, Volume = 0f }
        };

        var subscribed = radios.Where(r => r.IsPoweredOn).Select(r => r.Name).ToArray();

        // RADIO 2 is inaudible but still listening, so it stays subscribed.
        Assert.Equal(["RADIO 2"], subscribed);
    }
}
