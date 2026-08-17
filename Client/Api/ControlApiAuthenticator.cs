using System;
using System.Security.Cryptography;
using System.Text;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Checks presented tokens against the configured one.
    /// </summary>
    public sealed class ControlApiAuthenticator
    {
        private readonly string _token;

        public ControlApiAuthenticator(string? token)
        {
            _token = token ?? "";
        }

        /// <summary>True when a token is configured and sessions must present it.</summary>
        public bool RequiresToken => _token.Length > 0;

        public bool Verify(string? presented) => !RequiresToken || Matches(_token, presented);

        public ControlApiHandshakePolicy CreateHandshakePolicy() => new(RequiresToken, _token);

        /// <summary>
        /// Compares in fixed time so a caller cannot narrow the token down one
        /// character at a time by measuring how long a rejection takes.
        /// </summary>
        public static bool Matches(string? expected, string? presented)
        {
            var expectedBytes = Encoding.UTF8.GetBytes(expected ?? "");
            var presentedBytes = Encoding.UTF8.GetBytes(presented ?? "");
            if (expectedBytes.Length == 0) return false;
            return CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
        }

        /// <summary>Generates a token suitable for a non-loopback listener.</summary>
        public static string GenerateToken() =>
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
                .Replace("+", "")
                .Replace("/", "")
                .Replace("=", "");
    }
}
