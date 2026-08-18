using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Turns a parsed request into a call on the control surface. Holds no socket
    /// state, so the whole command catalog can be exercised directly in tests.
    /// </summary>
    public sealed class ControlApiCommandRouter
    {
        /// <summary>
        /// Commands a session may issue before presenting a token. They reveal
        /// nothing but the shape of the API.
        /// </summary>
        public static readonly string[] PreAuthenticationCommands =
        {
            "api.hello",
            "api.authenticate",
            "api.ping"
        };

        private readonly IRadioControlSurface _surface;
        private readonly ControlApiAuthenticator _authenticator;

        public ControlApiCommandRouter(IRadioControlSurface surface, ControlApiAuthenticator authenticator)
        {
            _surface = surface;
            _authenticator = authenticator;
        }

        public static bool IsPreAuthenticationCommand(string command) =>
            Array.Exists(PreAuthenticationCommands, candidate =>
                candidate.Equals(command, StringComparison.OrdinalIgnoreCase));

        public ControlApiResponse Execute(ControlApiSessionState session, ControlApiRequest request)
        {
            var command = (request.Command ?? "").Trim();

            try
            {
                if (_authenticator.RequiresToken && !session.IsAuthenticated && !IsPreAuthenticationCommand(command))
                {
                    throw new ControlApiException(
                        ControlApiException.UnauthorizedCode,
                        "Send api.authenticate with the configured token first.");
                }

                var result = Dispatch(session, command, new ControlApiParameters(request.Params));
                return ControlApiResponse.Success(request.Id, command, result);
            }
            catch (ControlApiException ex)
            {
                return ControlApiResponse.Failure(request.Id, command, ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                // A caller must always get an answer, even when the client misbehaves.
                return ControlApiResponse.Failure(request.Id, command, ControlApiException.FailedCode, ex.Message);
            }
        }

        private object? Dispatch(ControlApiSessionState session, string command, ControlApiParameters parameters) =>
            command.ToLowerInvariant() switch
            {
                "api.hello" => Hello(session),
                "api.ping" => new { pong = true },
                "api.authenticate" => Authenticate(session, parameters),
                "api.subscribe" => ChangeSubscriptions(session, parameters, subscribe: true),
                "api.unsubscribe" => ChangeSubscriptions(session, parameters, subscribe: false),

                "state.get" => _surface.GetSnapshot(),

                "radio.list" => new { radios = _surface.GetRadios() },
                "radio.get" => Radio(_surface.GetRadio(ResolveRadioIndex(parameters))),
                "radio.set" => Radio(_surface.ApplyRadioUpdate(ResolveRadioIndex(parameters), ReadRadioUpdate(parameters))),
                "radio.setfrequency" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { Frequency = parameters.RequireFloat("frequency") })),
                "radio.setchannel" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { Channel = parameters.RequireInt("channel") })),
                "radio.setchannelname" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { ChannelName = parameters.RequireString("name") })),
                "radio.setname" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { Name = parameters.RequireString("name") })),
                "radio.setpasscode" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { Passcode = parameters.RequireString("passcode") })),
                "radio.setvolume" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { VolumePercent = ReadRequiredVolumePercent(parameters) })),
                "radio.adjustvolume" => Radio(_surface.AdjustRadioVolume(
                    ResolveRadioIndex(parameters),
                    parameters.RequireInt("deltaPercent"))),
                "radio.setpower" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { PoweredOn = ReadRequiredPowerState(parameters) })),
                "radio.togglepower" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { TogglePower = true })),
                "radio.setear" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate { Ear = ControlApiParameters.ParseEar(parameters.RequireString("ear")) })),
                "radio.sethudcolor" => Radio(_surface.ApplyRadioUpdate(
                    ResolveRadioIndex(parameters),
                    new RadioUpdate
                    {
                        HudColorArgb = ControlApiParameters.ParseHudColorArgb(parameters.RequireString("color"))
                    })),
                "radio.getpresets" => Presets(_surface.GetRadio(ResolveRadioIndex(parameters))),
                "radio.setpreset" => Radio(_surface.SetRadioPreset(
                    ResolveRadioIndex(parameters),
                    parameters.RequireInt("channel"),
                    ReadPresetUpdate(parameters))),
                "radio.transmit" => Transmit(session, parameters),

                "connection.get" => _surface.GetConnection(),
                "connection.set" => _surface.ApplyConnectionUpdate(ReadConnectionUpdate(parameters)),
                "connection.connect" => _surface.SetConnected(true),
                "connection.disconnect" => _surface.SetConnected(false),

                "audio.get" => _surface.GetAudio(),
                "audio.getdevices" => _surface.GetAudioDevices(),
                "audio.set" => _surface.ApplyAudioUpdate(ReadAudioUpdate(parameters)),
                "audio.setmictest" => _surface.ApplyAudioUpdate(
                    new AudioUpdate { MicTestActive = parameters.RequireBool("active") }),

                "app.get" => _surface.GetApp(),
                "app.set" => _surface.ApplyAppUpdate(ReadAppUpdate(parameters)),
                "app.savesettings" => SaveSettings(),

                "transcription.get" => _surface.GetTranscription(),

                _ => throw new ControlApiException(
                    ControlApiException.UnknownCommandCode,
                    $"Unknown command '{command}'.")
            };

        private object Hello(ControlApiSessionState session) => new
        {
            name = "RadioRelay",
            version = ApplicationVersion.Current,
            protocolVersion = ControlApiJson.ProtocolVersion,
            authRequired = _authenticator.RequiresToken,
            authenticated = session.IsAuthenticated || !_authenticator.RequiresToken,
            radioCount = _surface.GetRadios().Length,
            events = ControlApiEventChannels.All
        };

        private object Authenticate(ControlApiSessionState session, ControlApiParameters parameters)
        {
            var token = parameters.RequireString("token");
            if (!_authenticator.Verify(token))
                throw new ControlApiException(ControlApiException.UnauthorizedCode, "Invalid API token.");

            session.IsAuthenticated = true;
            return new { authenticated = true };
        }

        private static object ChangeSubscriptions(
            ControlApiSessionState session,
            ControlApiParameters parameters,
            bool subscribe)
        {
            foreach (var requested in parameters.RequireStringList("events"))
            {
                var channel = ControlApiEventChannels.Normalize(requested);
                if (channel == "*" || channel == "all")
                {
                    foreach (var known in ControlApiEventChannels.All)
                    {
                        if (subscribe) session.Subscribe(known);
                        else session.Unsubscribe(known);
                    }
                    continue;
                }

                if (!ControlApiEventChannels.IsKnown(channel))
                {
                    throw ControlApiException.InvalidParams(
                        $"Unknown event stream '{requested}'; expected one of {string.Join(", ", ControlApiEventChannels.All)}.");
                }

                if (subscribe) session.Subscribe(channel);
                else session.Unsubscribe(channel);
            }

            return new { subscriptions = session.Subscriptions.OrderBy(name => name, StringComparer.Ordinal).ToArray() };
        }

        private object Transmit(ControlApiSessionState session, ControlApiParameters parameters)
        {
            var radioIndex = ResolveRadioIndex(parameters);
            var transmit = ReadRequiredTransmitState(parameters);
            var radio = _surface.SetRadioTransmit(radioIndex, transmit);

            // Remembered so dropping the connection releases anything still keyed.
            session.SetKeyed(radioIndex, transmit);
            return Radio(radio);
        }

        private object SaveSettings()
        {
            _surface.SaveSettings();
            return new { saved = true };
        }

        private static object Radio(RadioSnapshot radio) => new { radio };

        private static object Presets(RadioSnapshot radio) => new { radio.Index, radio.Name, radio.Presets };

        private static RadioUpdate ReadRadioUpdate(ControlApiParameters parameters)
        {
            var update = new RadioUpdate
            {
                Channel = parameters.OptionalInt("channel"),
                Frequency = parameters.OptionalFloat("frequency"),
                Passcode = parameters.OptionalString("passcode"),
                ChannelName = parameters.OptionalString("channelName"),
                Name = parameters.OptionalString("name"),
                VolumePercent = ReadOptionalVolumePercent(parameters),
                PoweredOn = parameters.OptionalBool("poweredOn") ?? parameters.OptionalBool("power"),
                Ear = parameters.Has("ear") ? ControlApiParameters.ParseEar(parameters.RequireString("ear")) : null,
                HudColorArgb = parameters.Has("hudColor")
                    ? ControlApiParameters.ParseHudColorArgb(parameters.RequireString("hudColor"))
                    : null
            };

            if (update.IsEmpty)
                throw ControlApiException.InvalidParams("radio.set needs at least one field to change.");

            return update;
        }

        private static RadioPresetUpdate ReadPresetUpdate(ControlApiParameters parameters)
        {
            var update = new RadioPresetUpdate
            {
                Name = parameters.OptionalString("name"),
                Frequency = parameters.OptionalFloat("frequency"),
                Passcode = parameters.OptionalString("passcode")
            };

            if (update.IsEmpty)
                throw ControlApiException.InvalidParams("radio.setPreset needs a name, frequency, or passcode.");

            return update;
        }

        private static ConnectionUpdate ReadConnectionUpdate(ControlApiParameters parameters)
        {
            var update = new ConnectionUpdate
            {
                Host = parameters.OptionalString("host") ?? parameters.OptionalString("server"),
                Port = parameters.OptionalInt("port"),
                Password = parameters.OptionalString("password"),
                Callsign = parameters.OptionalString("callsign")
            };

            if (update.IsEmpty)
                throw ControlApiException.InvalidParams("connection.set needs a host, port, password, or callsign.");

            return update;
        }

        private static AudioUpdate ReadAudioUpdate(ControlApiParameters parameters)
        {
            var update = new AudioUpdate
            {
                InputDeviceIndex = parameters.OptionalInt("inputDeviceIndex"),
                OutputDeviceIndex = parameters.OptionalInt("outputDeviceIndex"),
                InputGain = parameters.OptionalFloat("inputGain"),
                InputClickVolume = parameters.OptionalFloat("inputClickVolume"),
                OutputClickVolume = parameters.OptionalFloat("outputClickVolume"),
                TalkOverWarningVolume = parameters.OptionalFloat("talkOverWarningVolume"),
                PassthroughVolume = parameters.OptionalFloat("passthroughVolume"),
                ApplicationAmbienceGain = parameters.OptionalFloat("applicationAmbienceGain"),
                MicTestActive = parameters.OptionalBool("micTestActive")
            };

            if (update.IsEmpty)
                throw ControlApiException.InvalidParams("audio.set needs at least one field to change.");

            return update;
        }

        private static AppUpdate ReadAppUpdate(ControlApiParameters parameters)
        {
            var update = new AppUpdate
            {
                ControlLocked = parameters.OptionalBool("controlLocked"),
                StatusBarVisible = parameters.OptionalBool("statusBarVisible"),
                PttReleaseDelayMs = parameters.OptionalInt("pttReleaseDelayMs")
            };

            if (update.IsEmpty)
                throw ControlApiException.InvalidParams("app.set needs at least one field to change.");

            return update;
        }

        /// <summary>
        /// Volume arrives either as slider percent (0-300) or as a gain (0.0-3.0);
        /// both land on the same stored level.
        /// </summary>
        private static int? ReadOptionalVolumePercent(ControlApiParameters parameters)
        {
            var percent = parameters.OptionalInt("volumePercent");
            if (percent.HasValue) return percent;

            var gain = parameters.OptionalFloat("volume");
            return gain.HasValue ? (int)Math.Round(gain.Value * 100f) : null;
        }

        private static int ReadRequiredVolumePercent(ControlApiParameters parameters)
        {
            return ReadOptionalVolumePercent(parameters)
                   ?? throw ControlApiException.InvalidParams(
                       "radio.setVolume needs 'volumePercent' (0-300) or 'volume' (0.0-3.0).");
        }

        private static bool ReadRequiredPowerState(ControlApiParameters parameters)
        {
            if (parameters.Has("poweredOn")) return parameters.RequireBool("poweredOn");
            if (parameters.Has("on")) return parameters.RequireBool("on");
            if (parameters.Has("power")) return parameters.RequireBool("power");
            throw ControlApiException.InvalidParams("radio.setPower needs 'on' set to true or false.");
        }

        private static bool ReadRequiredTransmitState(ControlApiParameters parameters)
        {
            if (parameters.Has("transmit")) return parameters.RequireBool("transmit");
            if (parameters.Has("active")) return parameters.RequireBool("active");
            if (parameters.Has("on")) return parameters.RequireBool("on");
            throw ControlApiException.InvalidParams("radio.transmit needs 'transmit' set to true or false.");
        }

        /// <summary>
        /// Resolves the target radio from an index or a name, so callers can address
        /// radios however reads best in their script.
        /// </summary>
        private int ResolveRadioIndex(ControlApiParameters parameters)
        {
            if (!parameters.TryGet("radio", out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (parameters.TryGet("index", out var indexValue) && indexValue.ValueKind == JsonValueKind.Number)
                    return indexValue.GetInt32();
                throw ControlApiException.InvalidParams("Missing required parameter 'radio' (index or name).");
            }

            if (value.ValueKind == JsonValueKind.Number)
                return value.GetInt32();

            if (value.ValueKind != JsonValueKind.String)
                throw ControlApiException.InvalidParams("Parameter 'radio' must be an index or a radio name.");

            var text = (value.GetString() ?? "").Trim();
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedIndex))
                return parsedIndex;

            return ResolveRadioIndexByName(text);
        }

        private int ResolveRadioIndexByName(string name)
        {
            var radios = _surface.GetRadios();
            foreach (var radio in radios)
            {
                if (radio.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    radio.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return radio.Index;
                }
            }

            var known = string.Join(", ", radios.Select(radio => $"\"{radio.Name}\""));
            throw ControlApiException.InvalidParams($"No radio named '{name}'. Known radios: {known}.");
        }
    }
}
