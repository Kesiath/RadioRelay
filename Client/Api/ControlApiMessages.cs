using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// One command sent by a controlling program.
    /// </summary>
    public sealed class ControlApiRequest
    {
        /// <summary>Echoed back on the response; any JSON value, or absent.</summary>
        public JsonElement? Id { get; set; }

        public string? Command { get; set; }

        public JsonElement? Params { get; set; }
    }

    public sealed class ControlApiError
    {
        public required string Code { get; init; }
        public required string Message { get; init; }
    }

    /// <summary>
    /// Reply to exactly one <see cref="ControlApiRequest"/>.
    /// </summary>
    public sealed class ControlApiResponse
    {
        public string Type => "response";
        public JsonElement? Id { get; init; }
        public string Command { get; init; } = "";
        public bool Ok { get; init; }
        public object? Result { get; init; }
        public ControlApiError? Error { get; init; }

        public static ControlApiResponse Success(JsonElement? id, string command, object? result) =>
            new() { Id = id, Command = command, Ok = true, Result = result };

        public static ControlApiResponse Failure(JsonElement? id, string command, string code, string message) =>
            new()
            {
                Id = id,
                Command = command,
                Ok = false,
                Error = new ControlApiError { Code = code, Message = message }
            };
    }

    /// <summary>
    /// Unsolicited state change pushed to subscribed sessions.
    /// </summary>
    public sealed class ControlApiEventMessage
    {
        public string Type => "event";
        public string Event { get; init; } = "";
        public object? Data { get; init; }
    }

    /// <summary>
    /// Event streams a session can subscribe to. Every session starts subscribed
    /// to all of them so a simple client needs no setup call.
    /// </summary>
    public static class ControlApiEventChannels
    {
        public const string Radios = "radios";
        public const string Activity = "activity";
        public const string Presence = "presence";
        public const string Connection = "connection";
        public const string Log = "log";
        public const string Transcription = "transcription";

        public static readonly string[] All =
            { Radios, Activity, Presence, Connection, Log, Transcription };

        public static bool IsKnown(string channel) =>
            Array.Exists(All, candidate => candidate.Equals(channel, StringComparison.OrdinalIgnoreCase));

        public static string Normalize(string channel) => channel.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Per-connection state the router reads and updates. Kept free of socket
    /// types so command handling can be exercised without a network.
    /// </summary>
    public sealed class ControlApiSessionState
    {
        private readonly HashSet<string> _subscriptions =
            new(ControlApiEventChannels.All, StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<int> _keyedRadios = new();

        public bool IsAuthenticated { get; set; }

        public IReadOnlyCollection<string> Subscriptions => _subscriptions;

        /// <summary>
        /// Radios this session is currently keying. Tracked so a controller that
        /// drops off mid-transmission does not leave the microphone open.
        /// </summary>
        public IReadOnlyCollection<int> KeyedRadios => _keyedRadios;

        public bool WantsEvent(string channel) => _subscriptions.Contains(channel);

        public void Subscribe(string channel) => _subscriptions.Add(ControlApiEventChannels.Normalize(channel));

        public void Unsubscribe(string channel) => _subscriptions.Remove(ControlApiEventChannels.Normalize(channel));

        public void SetKeyed(int radioIndex, bool keyed)
        {
            if (keyed) _keyedRadios.Add(radioIndex);
            else _keyedRadios.Remove(radioIndex);
        }

        public int[] TakeKeyedRadios()
        {
            var keyed = new int[_keyedRadios.Count];
            _keyedRadios.CopyTo(keyed);
            _keyedRadios.Clear();
            return keyed;
        }
    }

    /// <summary>
    /// Shared JSON shape for everything on the wire: camelCase names, nulls omitted.
    /// </summary>
    public static class ControlApiJson
    {
        public const int ProtocolVersion = 1;

        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true
        };

        public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);

        /// <summary>
        /// Parses one inbound message, reporting caller mistakes as API errors
        /// rather than exceptions that would tear the connection down.
        /// </summary>
        public static ControlApiRequest ParseRequest(string payload)
        {
            ControlApiRequest? request;
            try
            {
                request = JsonSerializer.Deserialize<ControlApiRequest>(payload, Options);
            }
            catch (JsonException ex)
            {
                throw new ControlApiException(ControlApiException.InvalidMessageCode, $"Malformed JSON: {ex.Message}");
            }

            if (request == null)
                throw new ControlApiException(ControlApiException.InvalidMessageCode, "Empty message.");

            if (string.IsNullOrWhiteSpace(request.Command))
                throw new ControlApiException(ControlApiException.InvalidMessageCode, "Message is missing a command.");

            return request;
        }
    }
}
