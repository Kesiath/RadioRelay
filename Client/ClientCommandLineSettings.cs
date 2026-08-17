using System;
using System.Globalization;
using RadioRelay.Client.Api;

namespace RadioRelay.Client
{
    /// <summary>
    /// Reads control API overrides from the command line, so a launcher or game
    /// profile can switch the API on for one run without editing settings.json.
    /// Anything left unset falls through to the saved settings.
    /// </summary>
    public sealed class ClientCommandLineSettings
    {
        public bool? ApiEnabled { get; init; }
        public int? ApiPort { get; init; }
        public string? ApiBindAddress { get; init; }
        public string? ApiToken { get; init; }

        /// <summary>Arguments that were not understood, reported to the local log.</summary>
        public string[] UnknownArguments { get; init; } = Array.Empty<string>();

        public bool HasApiOverrides =>
            ApiEnabled.HasValue || ApiPort.HasValue || ApiBindAddress != null || ApiToken != null;

        public static ClientCommandLineSettings Parse(string[]? args)
        {
            bool? enabled = null;
            int? port = null;
            string? bindAddress = null;
            string? token = null;
            var unknown = new System.Collections.Generic.List<string>();

            var values = args ?? Array.Empty<string>();
            for (var index = 0; index < values.Length; index++)
            {
                var argument = (values[index] ?? "").Trim();
                if (argument.Length == 0) continue;

                var (name, inlineValue) = SplitArgument(argument);
                switch (name)
                {
                    case "--api":
                    case "-api":
                        // "--api" alone switches it on; "--api=false" switches it off.
                        enabled = inlineValue == null || ParseBoolean(inlineValue);
                        break;
                    case "--no-api":
                        enabled = false;
                        break;
                    case "--api-port":
                        if (TryTakeValue(values, ref index, inlineValue, out var portText) &&
                            int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPort))
                        {
                            port = parsedPort;
                            // A port on its own is a clear request to run the API.
                            enabled ??= true;
                        }
                        else
                        {
                            unknown.Add(argument);
                        }
                        break;
                    case "--api-bind":
                    case "--api-address":
                        if (TryTakeValue(values, ref index, inlineValue, out var address))
                        {
                            bindAddress = address;
                            enabled ??= true;
                        }
                        else
                        {
                            unknown.Add(argument);
                        }
                        break;
                    case "--api-token":
                        if (TryTakeValue(values, ref index, inlineValue, out var tokenText))
                        {
                            token = tokenText;
                            enabled ??= true;
                        }
                        else
                        {
                            unknown.Add(argument);
                        }
                        break;
                    default:
                        unknown.Add(argument);
                        break;
                }
            }

            return new ClientCommandLineSettings
            {
                ApiEnabled = enabled,
                ApiPort = port,
                ApiBindAddress = bindAddress,
                ApiToken = token,
                UnknownArguments = unknown.ToArray()
            };
        }

        /// <summary>
        /// Layers the overrides over saved options and returns the result, leaving
        /// the saved options untouched.
        /// </summary>
        public ControlApiOptions ApplyTo(ControlApiOptions saved)
        {
            var options = saved.Clone();
            if (ApiEnabled.HasValue) options.Enabled = ApiEnabled.Value;
            if (ApiPort.HasValue) options.Port = ApiPort.Value;
            if (ApiBindAddress != null) options.BindAddress = ApiBindAddress;
            if (ApiToken != null) options.Token = ApiToken;
            return options;
        }

        private static (string Name, string? Value) SplitArgument(string argument)
        {
            var separator = argument.IndexOf('=');
            return separator < 0
                ? (argument.ToLowerInvariant(), null)
                : (argument[..separator].ToLowerInvariant(), argument[(separator + 1)..]);
        }

        // Accepts both "--api-port 9000" and "--api-port=9000".
        private static bool TryTakeValue(string[] args, ref int index, string? inlineValue, out string value)
        {
            if (inlineValue != null)
            {
                value = inlineValue.Trim();
                return value.Length > 0;
            }

            if (index + 1 < args.Length)
            {
                var candidate = (args[index + 1] ?? "").Trim();
                if (candidate.Length > 0 && !candidate.StartsWith('-'))
                {
                    index++;
                    value = candidate;
                    return true;
                }
            }

            value = "";
            return false;
        }

        private static bool ParseBoolean(string value) =>
            !value.Equals("false", StringComparison.OrdinalIgnoreCase) &&
            !value.Equals("0", StringComparison.Ordinal) &&
            !value.Equals("off", StringComparison.OrdinalIgnoreCase);
    }
}
