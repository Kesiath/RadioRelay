using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Shared.Diagnostics;
using Timer = System.Threading.Timer;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Hosts the local WebSocket control API on a plain TCP socket.
    /// </summary>
    /// <remarks>
    /// The opening handshake is done by hand and framing is handed to the runtime's
    /// WebSocket implementation. That combination avoids HTTP.sys, which would
    /// otherwise demand an elevated <c>netsh http add urlacl</c> before a normal
    /// user could listen on a port.
    /// </remarks>
    public sealed class ControlApiServer : IDisposable
    {
        /// <summary>Radio state is coalesced over this window so an axis sweep cannot flood clients.</summary>
        private const int RadioPublishIntervalMs = 100;

        private const int MaxSessions = 16;

        private readonly IRadioControlSurface _surface;
        private readonly ControlApiOptions _options;
        private readonly Action<string> _log;
        private readonly IClientDiagnostics? _diagnostics;
        private readonly ControlApiAuthenticator _authenticator;
        private readonly ControlApiCommandRouter _router;

        private readonly List<ControlApiSession> _sessions = new();
        private readonly object _sessionLock = new();
        private readonly object _publishLock = new();

        private RadioSnapshot[]? _pendingRadios;
        private string _lastRadiosJson = "";
        private Timer? _radioPublishTimer;
        private TcpListener? _listener;
        private CancellationTokenSource? _cancellation;
        private bool _disposed;

        public ControlApiServer(
            IRadioControlSurface surface,
            ControlApiOptions options,
            Action<string> log,
            IClientDiagnostics? diagnostics = null)
        {
            _surface = surface;
            _options = options.Clone();
            _log = log;
            _diagnostics = diagnostics;
            _authenticator = new ControlApiAuthenticator(_options.Token);
            _router = new ControlApiCommandRouter(_surface, _authenticator);
        }

        public bool IsRunning { get; private set; }

        public string Endpoint => _options.DescribeEndpoint();

        public bool RequiresToken => _authenticator.RequiresToken;

        public int SessionCount
        {
            get { lock (_sessionLock) return _sessions.Count; }
        }

        internal ControlApiCommandRouter Router => _router;

        internal ControlApiAuthenticator Authenticator => _authenticator;

        internal IRadioControlSurface Surface => _surface;

        /// <summary>
        /// Binds the listener. Throws when the options are unusable or the port is
        /// taken; the caller decides how loudly to report that.
        /// </summary>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsRunning) return;

            var validation = _options.Validate();
            if (!validation.IsValid)
                throw new InvalidOperationException(validation.Error);

            var listener = new TcpListener(validation.Address, _options.Port);
            // Fail loudly if something already owns the port rather than sharing it.
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
            listener.Start();

            _listener = listener;
            _cancellation = new CancellationTokenSource();
            IsRunning = true;

            _radioPublishTimer = new Timer(
                _ => FlushRadioState(),
                null,
                RadioPublishIntervalMs,
                RadioPublishIntervalMs);

            _ = Task.Run(() => AcceptLoopAsync(listener, _cancellation.Token));

            _diagnostics?.LogLifecycle(ErrorCodes.ClientControlApiLifecycle, $"control API listening on {Endpoint}");
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;

            try { _cancellation?.Cancel(); } catch (ObjectDisposedException) { }
            try { _listener?.Stop(); } catch (Exception) { }
            _listener = null;

            _radioPublishTimer?.Dispose();
            _radioPublishTimer = null;

            ControlApiSession[] sessions;
            lock (_sessionLock)
            {
                sessions = _sessions.ToArray();
                _sessions.Clear();
            }

            // Sessions are closed but never waited on: one may be blocked marshalling
            // onto the UI thread, and this can run from that same thread on shutdown.
            foreach (var session in sessions) session.Close();

            _cancellation?.Dispose();
            _cancellation = null;

            _diagnostics?.LogLifecycle(ErrorCodes.ClientControlApiLifecycle, "control API stopped");
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                catch (Exception ex)
                {
                    _diagnostics?.LogException(ErrorCodes.ClientControlApiFailure, "control API accept failed", ex);
                    return;
                }

                if (SessionCount >= MaxSessions)
                {
                    // Refuse rather than queue: a controller that cannot connect is a
                    // clearer failure than one whose commands sit unanswered.
                    SafeCloseRejected(client);
                    continue;
                }

                var session = new ControlApiSession(this, client, _log, _diagnostics);
                _ = Task.Run(() => session.RunAsync(cancellationToken), CancellationToken.None);
            }
        }

        private static void SafeCloseRejected(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var payload = System.Text.Encoding.ASCII.GetBytes(
                        ControlApiHandshake.BuildRejectResponse(503, "Too many control API sessions"));
                    client.GetStream().Write(payload, 0, payload.Length);
                }
            }
            catch (Exception) { }
        }

        internal void Register(ControlApiSession session)
        {
            lock (_sessionLock) _sessions.Add(session);
        }

        internal void Unregister(ControlApiSession session)
        {
            lock (_sessionLock) _sessions.Remove(session);
        }

        /// <summary>
        /// Releases anything a departing session left keyed, so a controller that
        /// crashes mid-transmission cannot hold the microphone open.
        /// </summary>
        internal void ReleaseKeyedRadios(ControlApiSessionState state)
        {
            foreach (var radioIndex in state.TakeKeyedRadios())
            {
                try
                {
                    _surface.SetRadioTransmit(radioIndex, false);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogException(
                        ErrorCodes.ClientControlApiFailure,
                        "control API failed to release a keyed radio",
                        ex);
                }
            }
        }

        /// <summary>
        /// Queues the latest radio state. Publishing is deferred and de-duplicated,
        /// because volume axes and tuning produce far more changes than a client needs.
        /// </summary>
        public void PublishRadios(RadioSnapshot[] radios)
        {
            if (!IsRunning) return;
            lock (_publishLock) _pendingRadios = radios;
        }

        public void PublishActivity(RadioActivitySnapshot activity)
        {
            Broadcast(ControlApiEventChannels.Activity, "radio.activity", activity);
        }

        public void PublishPresence(PresenceSnapshot presence)
        {
            Broadcast(ControlApiEventChannels.Presence, "presence.changed", presence);
        }

        public void PublishConnection(ConnectionSnapshot connection)
        {
            Broadcast(ControlApiEventChannels.Connection, "connection.changed", connection);
        }

        public void PublishLog(string message)
        {
            Broadcast(ControlApiEventChannels.Log, "log.message", new { message });
        }

        /// <summary>
        /// Announces a subtitle or comms-recorder state change. Sent immediately rather
        /// than coalesced like radio state: these change a handful of times a session,
        /// and a panel lamp should follow the button without a delay.
        /// </summary>
        public void PublishTranscription(TranscriptionSnapshot transcription)
        {
            Broadcast(ControlApiEventChannels.Transcription, "transcription.changed", transcription);
        }

        private void FlushRadioState()
        {
            if (!IsRunning) return;

            RadioSnapshot[]? radios;
            lock (_publishLock)
            {
                radios = _pendingRadios;
                _pendingRadios = null;
            }

            if (radios == null) return;

            string json;
            try
            {
                json = ControlApiJson.Serialize(new { radios });
            }
            catch (Exception ex)
            {
                _diagnostics?.LogException(ErrorCodes.ClientControlApiFailure, "control API state serialise failed", ex);
                return;
            }

            lock (_publishLock)
            {
                if (json == _lastRadiosJson) return;
                _lastRadiosJson = json;
            }

            Broadcast(ControlApiEventChannels.Radios, "radios.changed", new { radios });
        }

        private void Broadcast(string channel, string eventName, object data)
        {
            if (!IsRunning) return;

            ControlApiSession[] sessions;
            lock (_sessionLock)
            {
                if (_sessions.Count == 0) return;
                sessions = _sessions.ToArray();
            }

            string payload;
            try
            {
                payload = ControlApiJson.Serialize(new ControlApiEventMessage { Event = eventName, Data = data });
            }
            catch (Exception ex)
            {
                _diagnostics?.LogException(ErrorCodes.ClientControlApiFailure, "control API event serialise failed", ex);
                return;
            }

            foreach (var session in sessions)
            {
                if (!session.WantsEvent(channel)) continue;
                session.QueueSend(payload);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
