using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// One parsed HTTP upgrade request.
    /// </summary>
    public sealed class ControlApiHandshakeRequest
    {
        public required string Method { get; init; }
        public required string Target { get; init; }
        public required IReadOnlyDictionary<string, string> Headers { get; init; }

        /// <summary>Path with the query string removed.</summary>
        public string Path
        {
            get
            {
                var separator = Target.IndexOf('?');
                return separator < 0 ? Target : Target[..separator];
            }
        }

        public string Query
        {
            get
            {
                var separator = Target.IndexOf('?');
                return separator < 0 ? "" : Target[(separator + 1)..];
            }
        }

        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : "";
    }

    /// <summary>
    /// Rules the handshake is measured against, derived from the API options.
    /// </summary>
    public sealed record ControlApiHandshakePolicy(bool RequiresToken, string Token);

    /// <summary>
    /// Outcome of a handshake: either an accept key to echo, or a status to refuse with.
    /// </summary>
    public sealed record ControlApiHandshakeResult(
        bool Accepted,
        string AcceptKey,
        bool PreAuthenticated,
        int StatusCode,
        string Reason)
    {
        public static ControlApiHandshakeResult Reject(int statusCode, string reason) =>
            new(false, "", false, statusCode, reason);

        public static ControlApiHandshakeResult Accept(string acceptKey, bool preAuthenticated) =>
            new(true, acceptKey, preAuthenticated, 101, "Switching Protocols");
    }

    /// <summary>
    /// Implements the RFC 6455 opening handshake. Framing afterwards is left to
    /// <see cref="System.Net.WebSockets.WebSocket.CreateFromStream"/>; only the
    /// HTTP upgrade is hand-rolled so the client can listen on a plain socket
    /// without needing an HTTP.sys URL reservation.
    /// </summary>
    public static class ControlApiHandshake
    {
        /// <summary>GUID RFC 6455 mixes into the client key.</summary>
        public const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        public const int MaxRequestBytes = 16 * 1024;

        public static string ComputeAcceptKey(string clientKey)
        {
            var digest = SHA1.HashData(Encoding.ASCII.GetBytes(clientKey.Trim() + WebSocketGuid));
            return Convert.ToBase64String(digest);
        }

        public static bool TryParse(string requestText, out ControlApiHandshakeRequest? request)
        {
            request = null;
            if (string.IsNullOrWhiteSpace(requestText)) return false;

            var lines = requestText.Replace("\r\n", "\n").Split('\n');
            var requestLine = lines[0].Split(' ');
            if (requestLine.Length < 3) return false;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 1; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line.Length == 0) break;

                var separator = line.IndexOf(':');
                if (separator <= 0) continue;

                var name = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                // Repeated headers join per RFC 9110; Connection is the one that matters here.
                headers[name] = headers.TryGetValue(name, out var existing) && existing.Length > 0
                    ? $"{existing}, {value}"
                    : value;
            }

            request = new ControlApiHandshakeRequest
            {
                Method = requestLine[0],
                Target = requestLine[1],
                Headers = headers
            };
            return true;
        }

        public static ControlApiHandshakeResult Evaluate(ControlApiHandshakeRequest request, ControlApiHandshakePolicy policy)
        {
            if (!request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                return ControlApiHandshakeResult.Reject(405, "Method Not Allowed");

            if (!request.Header("Upgrade").Contains("websocket", StringComparison.OrdinalIgnoreCase))
                return ControlApiHandshakeResult.Reject(400, "Expected a WebSocket upgrade");

            if (!request.Header("Connection").Contains("upgrade", StringComparison.OrdinalIgnoreCase))
                return ControlApiHandshakeResult.Reject(400, "Expected a WebSocket upgrade");

            if (request.Header("Sec-WebSocket-Version").Trim() != "13")
                return ControlApiHandshakeResult.Reject(426, "Unsupported WebSocket version");

            var key = request.Header("Sec-WebSocket-Key").Trim();
            if (!IsValidClientKey(key))
                return ControlApiHandshakeResult.Reject(400, "Missing or malformed Sec-WebSocket-Key");

            var presented = ExtractToken(request);
            var preAuthenticated = policy.RequiresToken && ControlApiAuthenticator.Matches(policy.Token, presented);

            // A browser page on any site can open a WebSocket to loopback, and the
            // same-origin policy does not stop it. An untokened API therefore refuses
            // anything that announces a web origin; scripts and native tools send none.
            if (!policy.RequiresToken && request.Header("Origin").Length > 0)
                return ControlApiHandshakeResult.Reject(403, "Browser origins require a configured API token");

            return ControlApiHandshakeResult.Accept(ComputeAcceptKey(key), preAuthenticated);
        }

        /// <summary>
        /// Reads a token from the Authorization header or the query string. Browsers
        /// cannot set handshake headers, so the query form exists for page clients.
        /// </summary>
        public static string ExtractToken(ControlApiHandshakeRequest request)
        {
            var authorization = request.Header("Authorization").Trim();
            if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return authorization[7..].Trim();

            foreach (var pair in request.Query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                if (separator <= 0) continue;
                if (!pair[..separator].Equals("token", StringComparison.OrdinalIgnoreCase)) continue;
                return Uri.UnescapeDataString(pair[(separator + 1)..]);
            }

            return "";
        }

        public static string BuildAcceptResponse(string acceptKey) =>
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptKey}\r\n" +
            "\r\n";

        public static string BuildRejectResponse(int statusCode, string reason)
        {
            var body = Encoding.UTF8.GetBytes(reason);
            return $"HTTP/1.1 {statusCode} {SanitizeReason(reason)}\r\n" +
                   "Content-Type: text/plain; charset=utf-8\r\n" +
                   $"Content-Length: {body.Length}\r\n" +
                   "Connection: close\r\n" +
                   "\r\n" +
                   reason;
        }

        private static bool IsValidClientKey(string key)
        {
            if (key.Length == 0) return false;
            Span<byte> decoded = stackalloc byte[24];
            return Convert.TryFromBase64String(key, decoded, out var written) && written == 16;
        }

        // Status lines cannot carry control characters, so collapse them to spaces.
        private static string SanitizeReason(string reason)
        {
            var builder = new StringBuilder(reason.Length);
            foreach (var character in reason)
                builder.Append(char.IsControl(character) ? ' ' : character);
            return builder.ToString();
        }
    }
}
