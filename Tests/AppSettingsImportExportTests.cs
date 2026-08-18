using System.Text.Json;
using RadioRelay.Client;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Tests;

public class AppSettingsImportExportTests
{
    [Fact]
    public void ExportToFile_uses_the_user_selected_file_name()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayNamedExportTests", Guid.NewGuid().ToString("N"));
        var selectedPath = Path.Combine(dir, "night-operation-profile.json");
        var settings = new AppSettings();

        var exportedPath = settings.ExportToFile(selectedPath);

        Assert.Equal(Path.GetFullPath(selectedPath), exportedPath);
        Assert.True(File.Exists(selectedPath));
    }

    // Transcription is machine-local: the model is a per-machine download and the CPU
    // cost is a per-machine decision, so a shared profile must never switch it on for
    // someone else or point them at a path that does not exist on their machine.
    [Fact]
    public void Exported_profiles_carry_no_transcription_settings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayTranscriptionExportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings
        {
            SubtitleX = 400,
            SubtitleY = 900
        };
        settings.Transcription.Enabled = true;
        settings.Transcription.Model = "small.en";
        settings.Transcription.TranscriptsDirectory = @"D:\squadron\logs";

        var json = File.ReadAllText(settings.ExportToDirectory(dir));

        Assert.DoesNotContain("Transcription", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("small.en", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("squadron", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Subtitle", json, StringComparison.OrdinalIgnoreCase);

        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Transcription_settings_survive_a_local_settings_round_trip()
    {
        var settings = new AppSettings { SubtitleX = 400, SubtitleY = 900 };
        settings.Transcription.Enabled = true;
        settings.Transcription.Model = "small.en";
        settings.Transcription.MaxLines = 6;
        settings.Transcription.TranscribeTransmit = false;

        var restored = JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }))!;

        Assert.True(restored.Transcription.Enabled);
        Assert.Equal("small.en", restored.Transcription.Model);
        Assert.Equal(6, restored.Transcription.MaxLines);
        Assert.False(restored.Transcription.TranscribeTransmit);
        Assert.Equal(400, restored.SubtitleX);
        Assert.Equal(900, restored.SubtitleY);
    }

    // Profiles written before subtitles existed have no Transcription section at all.
    [Fact]
    public void Settings_written_before_subtitles_existed_still_load()
    {
        var restored = JsonSerializer.Deserialize<AppSettings>("""{"ServerIp":"10.0.0.5"}""")!;

        Assert.NotNull(restored.Transcription);
        Assert.False(restored.Transcription.Enabled);
        Assert.Null(restored.SubtitleX);
    }

    [Fact]
    public void ExportToDirectory_writes_only_operational_drop_in_settings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayExportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings
        {
            ServerIp = "10.0.0.5",
            Port = 5060,
            ServerPassword = "briefing-key",
            Callsign = "Uzi 1",
            PttReleaseDelayMs = 450,
            ControlLockEnabled = true,
            InputDeviceIndex = 2,
            OutputDeviceIndex = 3,
            PassthroughDeviceId = "{render-endpoint}",
            PassthroughDeviceIndex = 6,
            PassthroughVolume = 1.8f,
            ApplicationAmbienceExecutablePath = @"C:\Games\Example\game.exe",
            ApplicationAmbienceProcessName = "game",
            ApplicationAmbienceGain = 0.62f,
            InputGain = 1.4f,
            InputClickVolume = 0.25f,
            TalkOverWarningVolume = 0.35f,
            OutputClickVolume = 0.45f,
            Radios = new List<RadioSettings>
            {
                new()
                {
                    Name = "RADIO 1",
                    LocalName = "Guard",
                    Frequency = 251.000f,
                    Volume = 0.75f,
                    Ear = RadioEar.Left,
                    Passcode = "red",
                    SelectedChannel = 1,
                    Channels = new List<RadioPresetSettings>
                    {
                        new() { Channel = 1, Name = "Guard", Frequency = 251.000f, Passcode = "red" },
                        new() { Channel = 2, Frequency = 260.500f, Passcode = "blue" }
                    },
                    HudColorArgb = 123,
                    HudX = 11,
                    HudY = 22,
                    PttPrimary = new PttSlotSettings { Type = PttBindingType.Keyboard, KeyCode = 65, DisplayName = "A" }
                }
            }
        };

        var exportedPath = settings.ExportToDirectory(dir);

        Assert.Equal(Path.Combine(dir, AppSettings.ExportFileName), exportedPath);
        Assert.True(File.Exists(exportedPath));
        using var document = JsonDocument.Parse(File.ReadAllText(exportedPath));
        var root = document.RootElement;

        Assert.Equal("10.0.0.5", root.GetProperty("ServerIp").GetString());
        Assert.Equal(5060, root.GetProperty("Port").GetInt32());
        Assert.Equal("briefing-key", root.GetProperty("ServerPassword").GetString());

        var radio = Assert.Single(root.GetProperty("Radios").EnumerateArray());
        Assert.Equal("RADIO 1", radio.GetProperty("Name").GetString());
        Assert.Equal(251.000f, radio.GetProperty("Frequency").GetSingle(), precision: 3);
        Assert.Equal("red", radio.GetProperty("Passcode").GetString());
        Assert.Equal(1, radio.GetProperty("SelectedChannel").GetInt32());
        var channels = radio.GetProperty("Channels").EnumerateArray().ToArray();
        Assert.Equal(2, channels.Length);
        Assert.Equal(2, channels[1].GetProperty("Channel").GetInt32());
        Assert.Equal(260.500f, channels[1].GetProperty("Frequency").GetSingle(), precision: 3);
        Assert.Equal("blue", channels[1].GetProperty("Passcode").GetString());
        Assert.Equal("Guard", channels[0].GetProperty("Name").GetString());

        Assert.False(root.TryGetProperty("Callsign", out _));
        Assert.False(root.TryGetProperty("PttReleaseDelayMs", out _));
        Assert.False(root.TryGetProperty("ControlLockEnabled", out _));
        Assert.False(root.TryGetProperty("InputDeviceIndex", out _));
        Assert.False(root.TryGetProperty("OutputDeviceIndex", out _));
        Assert.False(root.TryGetProperty("PassthroughDeviceId", out _));
        Assert.False(root.TryGetProperty("PassthroughDeviceIndex", out _));
        Assert.False(root.TryGetProperty("PassthroughVolume", out _));
        Assert.False(root.TryGetProperty("ApplicationAmbienceExecutablePath", out _));
        Assert.False(root.TryGetProperty("ApplicationAmbienceProcessName", out _));
        Assert.False(root.TryGetProperty("ApplicationAmbienceGain", out _));
        Assert.False(root.TryGetProperty("InputGain", out _));
        Assert.False(root.TryGetProperty("InputClickVolume", out _));
        Assert.False(root.TryGetProperty("TalkOverWarningVolume", out _));
        Assert.False(root.TryGetProperty("OutputClickVolume", out _));
        Assert.False(radio.TryGetProperty("Volume", out _));
        Assert.False(radio.TryGetProperty("Ear", out _));
        Assert.False(radio.TryGetProperty("PttPrimary", out _));
        Assert.False(radio.TryGetProperty("PttSecondary", out _));
        Assert.False(radio.TryGetProperty("HudColorArgb", out _));
        Assert.False(radio.TryGetProperty("HudX", out _));
        Assert.False(radio.TryGetProperty("HudY", out _));
        Assert.False(radio.TryGetProperty("LocalName", out _));
    }

    [Fact]
    public void ImportFromFile_reads_exported_operational_settings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "RadioRelayImportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var original = new AppSettings
        {
            ServerIp = "192.168.1.20",
            Port = 2302,
            ServerPassword = "operation",
            Callsign = "Overlord",
            InputGain = 1.4f,
            Radios = new List<RadioSettings>
            {
                new()
                {
                    Name = "RADIO 2",
                    Frequency = 310.250f,
                    Passcode = "strike",
                    SelectedChannel = 3,
                    Channels = new List<RadioPresetSettings>
                    {
                        new() { Channel = 1, Frequency = 305.500f, Passcode = "blue" },
                        new() { Channel = 3, Frequency = 310.250f, Passcode = "strike" }
                    }
                }
            }
        };
        var exportedPath = original.ExportToDirectory(dir);

        var imported = AppSettings.ImportFromFile(exportedPath);

        Assert.Equal("192.168.1.20", imported.ServerIp);
        Assert.Equal(2302, imported.Port);
        Assert.Equal("operation", imported.ServerPassword);
        Assert.Equal(string.Empty, imported.Callsign);
        Assert.Equal(1.0f, imported.InputGain);
        var radio = Assert.Single(imported.Radios);
        Assert.Equal("RADIO 2", radio.Name);
        Assert.Equal(310.250f, radio.Frequency);
        Assert.Equal("strike", radio.Passcode);
        Assert.Equal(3, radio.SelectedChannel);
        Assert.Equal(2, radio.Channels.Count);
        Assert.Equal(305.500f, radio.Channels.Single(channel => channel.Channel == 1).Frequency);
        Assert.Equal("blue", radio.Channels.Single(channel => channel.Channel == 1).Passcode);
        Assert.Equal(1.0f, radio.Volume);
        Assert.Equal(RadioEar.Both, radio.Ear);
    }

    [Fact]
    public void CopyFrom_imports_operational_settings_without_overwriting_local_controls()
    {
        var local = new AppSettings
        {
            ServerIp = "old.host",
            Port = 1111,
            ServerPassword = "old-password",
            Callsign = "LocalPilot",
            PttReleaseDelayMs = 650,
            ControlLockEnabled = true,
            InputDeviceIndex = 4,
            OutputDeviceIndex = 5,
            PassthroughDeviceId = "{local-render-endpoint}",
            PassthroughDeviceIndex = 6,
            PassthroughVolume = 1.7f,
            ApplicationAmbienceExecutablePath = @"C:\Games\Local\game.exe",
            ApplicationAmbienceProcessName = "game",
            ApplicationAmbienceGain = 0.74f,
            InputGain = 1.6f,
            InputClickVolume = 0.2f,
            TalkOverWarningVolume = 0.3f,
            OutputClickVolume = 0.4f,
            Radios = new List<RadioSettings>
            {
                new()
                {
                    Name = "RADIO 1",
                    LocalName = "Local Guard",
                    Frequency = 240.000f,
                    Volume = 0.45f,
                    Ear = RadioEar.Left,
                    Passcode = "old-red",
                    HudColorArgb = 456,
                    HudX = 33,
                    HudY = 44,
                    PttPrimary = new PttSlotSettings { Type = PttBindingType.Keyboard, KeyCode = 66, DisplayName = "B" }
                }
            }
        };
        var imported = new AppSettings
        {
            ServerIp = "new.host",
            Port = 2222,
            ServerPassword = "new-password",
            Callsign = "ImportedPilot",
            InputDeviceIndex = 99,
            OutputDeviceIndex = 98,
            PassthroughDeviceId = "{imported-render-endpoint}",
            PassthroughDeviceIndex = 97,
            PassthroughVolume = 0.2f,
            ApplicationAmbienceExecutablePath = @"C:\Games\Imported\other.exe",
            ApplicationAmbienceProcessName = "other",
            ApplicationAmbienceGain = 0.05f,
            InputGain = 0.1f,
            Radios = new List<RadioSettings>
            {
                new()
                {
                    Name = "RADIO 1",
                    Frequency = 255.000f,
                    Passcode = "new-blue",
                    SelectedChannel = 2,
                    Channels = new List<RadioPresetSettings>
                    {
                        new() { Channel = 1, Frequency = 251.000f, Passcode = "new-red" },
                        new() { Channel = 2, Frequency = 255.000f, Passcode = "new-blue" }
                    }
                }
            }
        };

        local.CopyFrom(imported);

        Assert.Equal("new.host", local.ServerIp);
        Assert.Equal(2222, local.Port);
        Assert.Equal("new-password", local.ServerPassword);
        Assert.Equal("LocalPilot", local.Callsign);
        Assert.Equal(650, local.PttReleaseDelayMs);
        Assert.True(local.ControlLockEnabled);
        Assert.Equal(4, local.InputDeviceIndex);
        Assert.Equal(5, local.OutputDeviceIndex);
        Assert.Equal("{local-render-endpoint}", local.PassthroughDeviceId);
        Assert.Equal(6, local.PassthroughDeviceIndex);
        Assert.Equal(1.7f, local.PassthroughVolume);
        Assert.Equal(@"C:\Games\Local\game.exe", local.ApplicationAmbienceExecutablePath);
        Assert.Equal("game", local.ApplicationAmbienceProcessName);
        Assert.Equal(0.74f, local.ApplicationAmbienceGain);
        Assert.Equal(1.6f, local.InputGain);
        Assert.Equal(0.2f, local.InputClickVolume);
        Assert.Equal(0.3f, local.TalkOverWarningVolume);
        Assert.Equal(0.4f, local.OutputClickVolume);

        var radio = Assert.Single(local.Radios);
        Assert.Equal("RADIO 1", radio.Name);
        Assert.Equal("Local Guard", radio.LocalName);
        Assert.Equal(255.000f, radio.Frequency);
        Assert.Equal("new-blue", radio.Passcode);
        Assert.Equal(2, radio.SelectedChannel);
        Assert.Equal(2, radio.Channels.Count);
        Assert.Equal("new-red", radio.Channels.Single(channel => channel.Channel == 1).Passcode);
        Assert.Equal(0.45f, radio.Volume);
        Assert.Equal(RadioEar.Left, radio.Ear);
        Assert.Equal(456, radio.HudColorArgb);
        Assert.Equal(33, radio.HudX);
        Assert.Equal(44, radio.HudY);
        Assert.Equal(PttBindingType.Keyboard, radio.PttPrimary.Type);
        Assert.Equal(66, radio.PttPrimary.KeyCode);
        Assert.Equal("B", radio.PttPrimary.DisplayName);
    }
}
