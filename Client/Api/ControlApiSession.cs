using System;
using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Shared.Diagnostics;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// One connected controlling program: performs the upgrade, then pumps
    /// request/response traffic until either side closes.
    /// </summary>
    internal sealed class ControlApiSession
    {
        private const int HandshakeTimeoutMs = 10_000;
        private const int AuthenticationTimeoutMs = 15_000;
        private const int MaxMessageBytes = 256 * 1024;
        private const int ReceiveBufferBytes = 8 * 1024;

        private readonly ControlApiServer _server;
        private readonly TcpClient _client;
        private readonly Action<string> _log;
        private readonly IClientDiagnostics? _diagnostics;
        private readonly ControlApiSessionState _state = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        private WebSocket? _socket;
        private string _remote = "";

        public ControlApiSession(
            ControlApiServer server,
            TcpClient client,
            Action<string> log,
            IClientDiagnostics? diagnostics)
        {
            _server = server;
            _client = client;
            _log = log;
            _diagnostics = diagnostics;
        }

        public bool WantsEvent(string channel) => _socket?.State == WebSocketState.Open && _state.WantsEvent(channel);

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            var registered = false;
            try
            {
                _remote = DescribeRemote();
                _client.NoDelay = true;

                using var stream = _client.GetStream();
                var accepted = await PerformHandshakeAsync(stream, cancellationToken).ConfigureAwait(false);
                if (!accepted) return;

                using var socket = WebSocket.CreateFromStream(
                    stream,
                    new WebSocketCreationOptions
                    {
                        IsServer = true,
                        KeepAliveInterval = TimeSpan.FromSeconds(20)
                    });
                _socket = socket;

                // Greet before joining the broadcast list, so api.ready is always the
                // first frame a client sees. Registering first would let an event —
                // including this session's own connection log line — race ahead of it.
                await SendReadyAsync(cancellationToken).ConfigureAwait(false);

                _server.Register(this);
                registered = true;
                _log($"Control API client connected from {_remote}.");

                StartAuthenticationTimeout();
                await ReceiveLoopAsync(socket, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            catch (SocketException) { }
            catch (WebSocketException) { }
            catch (Exception ex)
            {
                _diagnostics?.LogException(ErrorCodes.ClientControlApiFailure, "control API session failed", ex);
            }
            finally
            {
                _server.ReleaseKeyedRadios(_state);
                if (registered)
                {
                    _server.Unregister(this);
                    _log($"Control API client disconnected from {_remote}.");
                }

                Close();
                _sendLock.Dispose();
            }
        }

        /// <summary>
        /// Reads the HTTP upgrade request and answers it. Returns false when the
        /// request was refused and the connection should simply end.
        /// </summary>
        private async Task<bool> PerformHandshakeAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HandshakeTimeoutMs);

            var buffer = new byte[ControlApiHandshake.MaxRequestBytes];
            var total = 0;
            var terminatorIndex = -1;

            while (total < buffer.Length)
            {
                var read = await stream
                    .ReadAsync(buffer.AsMemory(total, buffer.Length - total), timeout.Token)
                    .ConfigureAwait(false);
                if (read == 0) return false;

                total += read;
                terminatorIndex = IndexOfHeaderTerminator(buffer, total);
                if (terminatorIndex >= 0) break;
            }

            if (terminatorIndex < 0)
            {
                await WriteTextAsync(stream, ControlApiHandshake.BuildRejectResponse(431, "Request headers too large"), timeout.Token)
                    .ConfigureAwait(false);
                return false;
            }

            var requestText = Encoding.UTF8.GetString(buffer, 0, terminatorIndex);
            if (!ControlApiHandshake.TryParse(requestText, out var request) || request == null)
            {
                await WriteTextAsync(stream, ControlApiHandshake.BuildRejectResponse(400, "Malformed request"), timeout.Token)
                    .ConfigureAwait(false);
                return false;
            }

            var result = ControlApiHandshake.Evaluate(request, _server.Authenticator.CreateHandshakePolicy());
            if (!result.Accepted)
            {
                _log($"Control API refused {_remote}: {result.Reason}.");
                await WriteTextAsync(stream, ControlApiHandshake.BuildRejectResponse(result.StatusCode, result.Reason), timeout.Token)
                    .ConfigureAwait(false);
                return false;
            }

            _state.IsAuthenticated = result.PreAuthenticated || !_server.RequiresToken;
            await WriteTextAsync(stream, ControlApiHandshake.BuildAcceptResponse(result.AcceptKey), timeout.Token)
                .ConfigureAwait(false);
            return true;
        }

        private static int IndexOfHeaderTerminator(byte[] buffer, int length)
        {
            for (var index = 3; index < length; index++)
            {
                if (buffer[index] == (byte)'\n' && buffer[index - 1] == (byte)'\r' &&
                    buffer[index - 2] == (byte)'\n' && buffer[index - 3] == (byte)'\r')
                {
                    return index + 1;
                }
            }
            return -1;
        }

        private static async Task WriteTextAsync(NetworkStream stream, string text, CancellationToken cancellationToken)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Announces the protocol before any request, so a client can adapt without
        /// having to ask first.
        /// </summary>
        private Task SendReadyAsync(CancellationToken cancellationToken)
        {
            var ready = new ControlApiEventMessage
            {
                Event = "api.ready",
                Data = new
                {
                    name = "RadioRelay",
                    version = ApplicationVersion.Current,
                    protocolVersion = ControlApiJson.ProtocolVersion,
                    authRequired = _server.RequiresToken,
                    authenticated = _state.IsAuthenticated,
                    events = ControlApiEventChannels.All
                }
            };

            return SendAsync(ControlApiJson.Serialize(ready), cancellationToken);
        }

        /// <summary>
        /// Drops a session that connects but never authenticates, so an unusable
        /// socket cannot sit against the session budget indefinitely.
        /// </summary>
        private void StartAuthenticationTimeout()
        {
            if (!_server.RequiresToken || _state.IsAuthenticated) return;

            _ = Task.Delay(AuthenticationTimeoutMs).ContinueWith(_ =>
            {
                if (_state.IsAuthenticated) return;
                _log($"Control API closed {_remote}: no token presented.");
                Close();
            }, TaskScheduler.Default);
        }

        private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken cancellationToken)
        {
            var buffer = new byte[ReceiveBufferBytes];

            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;

                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                        .ConfigureAwait(false);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseAsync(socket, WebSocketCloseStatus.NormalClosure, "", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    if (message.Length + result.Count > MaxMessageBytes)
                    {
                        await CloseAsync(socket, WebSocketCloseStatus.MessageTooBig, "Message too large", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    await CloseAsync(socket, WebSocketCloseStatus.InvalidMessageType, "Text frames only", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                var payload = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                var response = Handle(payload);
                await SendAsync(ControlApiJson.Serialize(response), cancellationToken).ConfigureAwait(false);
            }
        }

        private ControlApiResponse Handle(string payload)
        {
            ControlApiRequest request;
            try
            {
                request = ControlApiJson.ParseRequest(payload);
            }
            catch (ControlApiException ex)
            {
                return ControlApiResponse.Failure(null, "", ex.Code, ex.Message);
            }

            return _server.Router.Execute(_state, request);
        }

        private static async Task CloseAsync(
            WebSocket socket,
            WebSocketCloseStatus status,
            string description,
            CancellationToken cancellationToken)
        {
            try
            {
                await socket.CloseAsync(status, description, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Sends without blocking the caller. Broadcasts come from UI and timer
        /// threads, which must never wait on a slow or wedged socket.
        /// </summary>
        public void QueueSend(string payload)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await SendAsync(payload, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    Close();
                }
            });
        }

        private async Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            var socket = _socket;
            if (socket == null || socket.State != WebSocketState.Open) return;

            var bytes = Encoding.UTF8.GetBytes(payload);
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (socket.State != WebSocketState.Open) return;
                await socket
                    .SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                // Disposal races a send in flight when the server stops.
                try { _sendLock.Release(); } catch (ObjectDisposedException) { }
            }
        }

        public void Close()
        {
            try { _socket?.Abort(); } catch (Exception) { }
            try { _client.Close(); } catch (Exception) { }
        }

        private string DescribeRemote()
        {
            try
            {
                return _client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            }
            catch (Exception)
            {
                return "unknown";
            }
        }
    }
}
