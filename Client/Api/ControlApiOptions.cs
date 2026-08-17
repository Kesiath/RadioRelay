using System;
using System.Net;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Result of checking a <see cref="ControlApiOptions"/> before binding a socket.
    /// </summary>
    public sealed record ControlApiValidation(
        bool IsValid,
        string Error,
        IPAddress Address,
        bool IsLoopback,
        bool RequiresToken)
    {
        public static ControlApiValidation Invalid(string error) =>
            new(false, error, IPAddress.Loopback, IsLoopback: true, RequiresToken: false);
    }

    /// <summary>
    /// Configures the local WebSocket control API. The API is off until it is
    /// switched on deliberately, because it hands full control of the radios to
    /// any program that can reach the port.
    /// </summary>
    public sealed class ControlApiOptions
    {
        public const int DefaultPort = 8765;
        public const string DefaultBindAddress = "127.0.0.1";

        /// <summary>
        /// Shortest token accepted when the API listens beyond loopback. Off-machine
        /// listeners are reachable by anything on the network, so a guessable token
        /// is treated as a configuration error rather than a warning.
        /// </summary>
        public const int MinimumRemoteTokenLength = 16;

        public bool Enabled { get; set; }
        public int Port { get; set; } = DefaultPort;
        public string BindAddress { get; set; } = DefaultBindAddress;

        /// <summary>Blank means no token; only allowed while bound to loopback.</summary>
        public string Token { get; set; } = "";

        public ControlApiOptions Clone() => new()
        {
            Enabled = Enabled,
            Port = Port,
            BindAddress = BindAddress,
            Token = Token
        };

        public ControlApiValidation Validate()
        {
            if (Port is < 1 or > 65535)
                return ControlApiValidation.Invalid($"Control API port {Port} is outside 1-65535.");

            if (!TryResolveBindAddress(BindAddress, out var address))
                return ControlApiValidation.Invalid($"Control API bind address '{BindAddress}' is not a valid IP address.");

            var isLoopback = IPAddress.IsLoopback(address);
            var token = Token ?? "";

            if (!isLoopback && token.Length < MinimumRemoteTokenLength)
            {
                return ControlApiValidation.Invalid(
                    $"Control API bound to {address} needs a token of at least {MinimumRemoteTokenLength} characters.");
            }

            return new ControlApiValidation(
                IsValid: true,
                Error: "",
                Address: address,
                IsLoopback: isLoopback,
                RequiresToken: token.Length > 0);
        }

        /// <summary>
        /// Accepts literal addresses plus the names operators reach for by habit.
        /// </summary>
        public static bool TryResolveBindAddress(string? value, out IPAddress address)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0)
            {
                address = IPAddress.Loopback;
                return true;
            }

            if (text.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                address = IPAddress.Loopback;
                return true;
            }

            if (text.Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                address = IPAddress.Any;
                return true;
            }

            return IPAddress.TryParse(text, out address!);
        }

        /// <summary>Address a caller connects to, using loopback for wildcard binds.</summary>
        public string DescribeEndpoint()
        {
            var validation = Validate();
            var host = validation.Address.Equals(IPAddress.Any) || validation.Address.Equals(IPAddress.IPv6Any)
                ? "127.0.0.1"
                : validation.Address.ToString();
            return host.Contains(':') ? $"ws://[{host}]:{Port}/" : $"ws://{host}:{Port}/";
        }
    }
}
