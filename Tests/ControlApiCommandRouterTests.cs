using System.Linq;
using System.Text.Json;
using RadioRelay.Client.Api;

namespace RadioRelay.Tests;

public class ControlApiCommandRouterTests
{
    private static ControlApiRequest Request(string command, string? parametersJson = null)
    {
        var payload = parametersJson == null
            ? $$"""{"id":1,"command":"{{command}}"}"""
            : $$"""{"id":1,"command":"{{command}}","params":{{parametersJson}}}""";
        return ControlApiJson.ParseRequest(payload);
    }

    private static (ControlApiCommandRouter Router, FakeRadioControlSurface Surface, ControlApiSessionState Session)
        CreateRouter(string token = "")
    {
        var surface = new FakeRadioControlSurface();
        var router = new ControlApiCommandRouter(surface, new ControlApiAuthenticator(token));
        return (router, surface, new ControlApiSessionState());
    }

    private static JsonElement ResultOf(ControlApiResponse response)
    {
        Assert.True(response.Ok, response.Error?.Message);
        return JsonSerializer.SerializeToElement(response.Result, ControlApiJson.Options);
    }

    [Fact]
    public void Transcription_state_is_reported_over_the_api()
    {
        var (router, surface, session) = CreateRouter();
        surface.Transcription = new TranscriptionSnapshot
        {
            SubtitlesEnabled = true,
            ModelInstalled = true,
            Model = "base.en",
            ModelDisplayName = "Base (English)",
            TranscribeReceive = true,
            TranscribeTransmit = true,
            Recording = true,
            RecordingPath = @"C:\logs\comms-2026-08-17_143102.txt",
            RecordedTransmissions = 37
        };

        var result = ResultOf(router.Execute(session, Request("transcription.get")));

        Assert.True(result.GetProperty("subtitlesEnabled").GetBoolean());
        Assert.True(result.GetProperty("recording").GetBoolean());
        Assert.Equal("base.en", result.GetProperty("model").GetString());
        Assert.Equal(37, result.GetProperty("recordedTransmissions").GetInt32());
        Assert.EndsWith("comms-2026-08-17_143102.txt", result.GetProperty("recordingPath").GetString());
    }

    // A panel needs to distinguish "off" from "still loading the model".
    [Fact]
    public void Loading_the_speech_model_is_reported_separately_from_being_on()
    {
        var (router, surface, session) = CreateRouter();
        surface.Transcription = new TranscriptionSnapshot
        {
            SubtitlesEnabled = false,
            SubtitlesStarting = true,
            ModelInstalled = true
        };

        var result = ResultOf(router.Execute(session, Request("transcription.get")));

        Assert.False(result.GetProperty("subtitlesEnabled").GetBoolean());
        Assert.True(result.GetProperty("subtitlesStarting").GetBoolean());
    }

    [Fact]
    public void A_missing_speech_model_is_reported_so_a_controller_can_explain_why()
    {
        var (router, surface, session) = CreateRouter();
        surface.Transcription = new TranscriptionSnapshot { ModelInstalled = false, Model = "small.en" };

        var result = ResultOf(router.Execute(session, Request("transcription.get")));

        Assert.False(result.GetProperty("modelInstalled").GetBoolean());
        Assert.Equal("small.en", result.GetProperty("model").GetString());
    }

    [Fact]
    public void Full_state_carries_transcription_alongside_the_radios()
    {
        var (router, surface, session) = CreateRouter();
        surface.Transcription = new TranscriptionSnapshot { SubtitlesEnabled = true, Recording = true };

        var result = ResultOf(router.Execute(session, Request("state.get")));

        var transcription = result.GetProperty("transcription");
        Assert.True(transcription.GetProperty("subtitlesEnabled").GetBoolean());
        Assert.True(transcription.GetProperty("recording").GetBoolean());
    }

    [Fact]
    public void Not_recording_reports_no_path_rather_than_a_blank_one()
    {
        var (router, surface, session) = CreateRouter();
        surface.Transcription = new TranscriptionSnapshot { Recording = false, RecordingPath = null };

        var result = ResultOf(router.Execute(session, Request("transcription.get")));

        Assert.False(result.GetProperty("recording").GetBoolean());
        Assert.False(result.TryGetProperty("recordingPath", out _));
    }

    [Fact]
    public void Sessions_receive_transcription_events_without_asking()
    {
        var session = new ControlApiSessionState();

        Assert.True(session.WantsEvent(ControlApiEventChannels.Transcription));
        Assert.Contains(ControlApiEventChannels.Transcription, ControlApiEventChannels.All);
        Assert.True(ControlApiEventChannels.IsKnown("transcription"));
    }

    [Fact]
    public void Transcription_events_can_be_unsubscribed_like_any_other_channel()
    {
        var (router, _, session) = CreateRouter();

        var response = router.Execute(
            session, Request("api.unsubscribe", """{"events":["transcription"]}"""));

        Assert.True(response.Ok, response.Error?.Message);
        Assert.False(session.WantsEvent(ControlApiEventChannels.Transcription));
        Assert.True(session.WantsEvent(ControlApiEventChannels.Radios));
    }

    [Fact]
    public void Hello_advertises_the_transcription_event_channel()
    {
        var (router, _, session) = CreateRouter();

        var result = ResultOf(router.Execute(session, Request("api.hello")));

        var events = result.GetProperty("events").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("transcription", events);
    }

    [Fact]
    public void Setting_a_frequency_by_radio_index_retunes_the_radio()
    {
        var (router, surface, session) = CreateRouter();

        var response = router.Execute(session, Request("radio.setFrequency", """{"radio":1,"frequency":305.125}"""));

        Assert.True(response.Ok);
        Assert.Equal(305.125f, surface.GetRadio(1).Frequency);
    }

    [Fact]
    public void A_radio_can_be_addressed_by_name_as_well_as_by_index()
    {
        var (router, surface, session) = CreateRouter();

        var response = router.Execute(session, Request("radio.setChannel", """{"radio":"RADIO 3","channel":7}"""));

        Assert.True(response.Ok);
        Assert.Equal(7, surface.GetRadio(2).Channel);
    }

    [Fact]
    public void An_unknown_radio_name_reports_the_names_that_do_exist()
    {
        var (router, _, session) = CreateRouter();

        var response = router.Execute(session, Request("radio.get", """{"radio":"SATCOM"}"""));

        Assert.False(response.Ok);
        Assert.Equal(ControlApiException.InvalidParamsCode, response.Error!.Code);
        Assert.Contains("RADIO 1", response.Error.Message);
    }

    [Fact]
    public void Volume_accepts_either_slider_percent_or_gain()
    {
        var (router, surface, session) = CreateRouter();

        router.Execute(session, Request("radio.setVolume", """{"radio":0,"volumePercent":250}"""));
        Assert.Equal(250, surface.GetRadio(0).VolumePercent);

        router.Execute(session, Request("radio.setVolume", """{"radio":0,"volume":0.5}"""));
        Assert.Equal(50, surface.GetRadio(0).VolumePercent);
    }

    [Fact]
    public void Volume_beyond_the_slider_range_is_refused()
    {
        var (router, surface, session) = CreateRouter();

        var response = router.Execute(session, Request("radio.setVolume", """{"radio":0,"volumePercent":400}"""));

        Assert.False(response.Ok);
        Assert.Equal(ControlApiException.InvalidParamsCode, response.Error!.Code);
        Assert.Equal(100, surface.GetRadio(0).VolumePercent);
    }

    [Fact]
    public void A_batch_update_applies_every_field_in_one_call()
    {
        var (router, surface, session) = CreateRouter();

        var response = router.Execute(session, Request(
            "radio.set",
            """{"radio":0,"channel":4,"frequency":121.5,"passcode":"alpha","ear":"left","poweredOn":false}"""));

        Assert.True(response.Ok, response.Error?.Message);
        var radio = surface.GetRadio(0);
        Assert.Equal(4, radio.Channel);
        Assert.Equal(121.5f, radio.Frequency);
        Assert.Equal("alpha", radio.Passcode);
        Assert.True(radio.Encrypted);
        Assert.Equal("left", radio.Ear);
        Assert.False(radio.PoweredOn);
    }

    [Fact]
    public void Toggling_power_flips_the_switch_without_the_caller_tracking_it()
    {
        var (router, surface, session) = CreateRouter();

        router.Execute(session, Request("radio.togglePower", """{"radio":0}"""));
        Assert.False(surface.GetRadio(0).PoweredOn);

        router.Execute(session, Request("radio.togglePower", """{"radio":0}"""));
        Assert.True(surface.GetRadio(0).PoweredOn);
    }

    [Fact]
    public void Keying_a_radio_records_it_against_the_session()
    {
        var (router, surface, session) = CreateRouter();

        router.Execute(session, Request("radio.transmit", """{"radio":2,"transmit":true}"""));

        Assert.True(surface.IsTransmitting(2));
        Assert.Contains(2, session.KeyedRadios);

        router.Execute(session, Request("radio.transmit", """{"radio":2,"transmit":false}"""));

        Assert.False(surface.IsTransmitting(2));
        Assert.Empty(session.KeyedRadios);
    }

    [Fact]
    public void Keying_a_switched_off_radio_fails_rather_than_transmitting_silently()
    {
        var (router, surface, session) = CreateRouter();
        router.Execute(session, Request("radio.setPower", """{"radio":0,"on":false}"""));

        var response = router.Execute(session, Request("radio.transmit", """{"radio":0,"transmit":true}"""));

        Assert.False(response.Ok);
        Assert.Equal(ControlApiException.FailedCode, response.Error!.Code);
        Assert.False(surface.IsTransmitting(0));
    }

    [Fact]
    public void A_preset_can_be_edited_without_tuning_to_it()
    {
        var (router, surface, session) = CreateRouter();

        var response = router.Execute(session, Request(
            "radio.setPreset",
            """{"radio":0,"channel":5,"name":"TOWER","frequency":118.7,"passcode":"bravo"}"""));

        Assert.True(response.Ok, response.Error?.Message);
        var preset = surface.GetRadio(0).Presets.Single(candidate => candidate.Channel == 5);
        Assert.Equal("TOWER", preset.Name);
        Assert.Equal(118.7f, preset.Frequency);
        Assert.True(preset.Encrypted);
        // Still tuned to channel one.
        Assert.Equal(1, surface.GetRadio(0).Channel);
    }

    [Fact]
    public void Hud_colours_round_trip_as_hex()
    {
        var (router, surface, session) = CreateRouter();

        router.Execute(session, Request("radio.setHudColor", """{"radio":0,"color":"#FF8800"}"""));

        Assert.Equal("#FF8800", surface.GetRadio(0).HudColor);
    }

    [Fact]
    public void An_unknown_command_is_named_in_the_error()
    {
        var (router, _, session) = CreateRouter();

        var response = router.Execute(session, Request("radio.explode"));

        Assert.False(response.Ok);
        Assert.Equal(ControlApiException.UnknownCommandCode, response.Error!.Code);
        Assert.Contains("radio.explode", response.Error.Message);
    }

    [Fact]
    public void Commands_are_refused_until_a_token_is_presented()
    {
        var (router, _, session) = CreateRouter("s3cret-token-value");

        var refused = router.Execute(session, Request("state.get"));
        Assert.False(refused.Ok);
        Assert.Equal(ControlApiException.UnauthorizedCode, refused.Error!.Code);

        var wrong = router.Execute(session, Request("api.authenticate", """{"token":"guess"}"""));
        Assert.False(wrong.Ok);
        Assert.False(session.IsAuthenticated);

        var accepted = router.Execute(session, Request("api.authenticate", """{"token":"s3cret-token-value"}"""));
        Assert.True(accepted.Ok);
        Assert.True(session.IsAuthenticated);

        Assert.True(router.Execute(session, Request("state.get")).Ok);
    }

    [Fact]
    public void Hello_and_ping_answer_before_authentication()
    {
        var (router, _, session) = CreateRouter("s3cret-token-value");

        Assert.True(router.Execute(session, Request("api.hello")).Ok);
        Assert.True(router.Execute(session, Request("api.ping")).Ok);
    }

    [Fact]
    public void Subscriptions_can_be_narrowed_to_the_streams_a_client_cares_about()
    {
        var (router, _, session) = CreateRouter();

        router.Execute(session, Request("api.unsubscribe", """{"events":["*"]}"""));
        Assert.Empty(session.Subscriptions);

        var response = router.Execute(session, Request("api.subscribe", """{"events":["radios","activity"]}"""));

        Assert.True(response.Ok);
        Assert.True(session.WantsEvent(ControlApiEventChannels.Radios));
        Assert.True(session.WantsEvent(ControlApiEventChannels.Activity));
        Assert.False(session.WantsEvent(ControlApiEventChannels.Log));
    }

    [Fact]
    public void An_unknown_event_stream_is_refused()
    {
        var (router, _, session) = CreateRouter();

        var response = router.Execute(session, Request("api.subscribe", """{"events":["telemetry"]}"""));

        Assert.False(response.Ok);
        Assert.Equal(ControlApiException.InvalidParamsCode, response.Error!.Code);
    }

    [Fact]
    public void State_get_returns_app_connection_audio_and_radios_together()
    {
        var (router, _, session) = CreateRouter();

        var result = ResultOf(router.Execute(session, Request("state.get")));

        Assert.Equal(3, result.GetProperty("radios").GetArrayLength());
        Assert.Equal("disconnected", result.GetProperty("connection").GetProperty("status").GetString());
        Assert.True(result.GetProperty("audio").TryGetProperty("inputGain", out _));
        Assert.True(result.GetProperty("app").TryGetProperty("pttReleaseDelayMs", out _));
    }

    [Fact]
    public void Connection_settings_can_be_changed_and_the_link_brought_up()
    {
        var (router, surface, session) = CreateRouter();

        router.Execute(session, Request("connection.set", """{"host":"10.0.0.5","port":2400,"callsign":"HAWK"}"""));
        router.Execute(session, Request("connection.connect"));

        Assert.Equal("10.0.0.5", surface.Connection.Host);
        Assert.Equal(2400, surface.Connection.Port);
        Assert.Equal("HAWK", surface.Connection.Callsign);
        Assert.True(surface.Connection.Connected);

        router.Execute(session, Request("connection.disconnect"));
        Assert.False(surface.Connection.Connected);
    }

    [Fact]
    public void Audio_levels_can_be_set_over_the_api()
    {
        var (router, surface, session) = CreateRouter();

        var response = router.Execute(session, Request("audio.set", """{"inputGain":1.5,"outputClickVolume":0.25}"""));

        Assert.True(response.Ok, response.Error?.Message);
        Assert.Equal(1.5f, surface.Audio.InputGain);
        Assert.Equal(0.25f, surface.Audio.OutputClickVolume);
    }

    [Fact]
    public void App_state_covers_the_control_lock_and_status_bar()
    {
        var (router, surface, session) = CreateRouter();

        router.Execute(session, Request("app.set", """{"controlLocked":true,"statusBarVisible":false}"""));

        Assert.True(surface.App.ControlLocked);
        Assert.False(surface.App.StatusBarVisible);
    }

    [Fact]
    public void A_command_with_no_changes_is_refused_rather_than_silently_ignored()
    {
        var (router, _, session) = CreateRouter();

        var response = router.Execute(session, Request("radio.set", """{"radio":0}"""));

        Assert.False(response.Ok);
        Assert.Equal(ControlApiException.InvalidParamsCode, response.Error!.Code);
    }

    [Fact]
    public void Malformed_json_reports_an_invalid_message_instead_of_throwing()
    {
        var exception = Assert.Throws<ControlApiException>(() => ControlApiJson.ParseRequest("{ not json"));

        Assert.Equal(ControlApiException.InvalidMessageCode, exception.Code);
    }

    [Fact]
    public void The_request_id_is_echoed_so_replies_can_be_matched_to_calls()
    {
        var (router, _, session) = CreateRouter();
        var request = ControlApiJson.ParseRequest("""{"id":"abc-123","command":"api.ping"}""");

        var response = router.Execute(session, request);

        Assert.Equal("abc-123", response.Id!.Value.GetString());
        Assert.Equal("api.ping", response.Command);
    }
}
