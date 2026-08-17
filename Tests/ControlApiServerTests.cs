using System;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RadioRelay.Client.Api;

namespace RadioRelay.Tests;

/// <summary>
/// Drives the API the way a controlling program would: a real WebSocket over a
/// real socket, so the hand-rolled handshake and the runtime's framing are both
/// exercised end to end.
/// </summary>
public class ControlApiServerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static ControlApiServer StartServer(FakeRadioControlSurface surface, out int port, string token = "")
    {
        port = FreePort();
        var server = new ControlApiServer(
            surface,
            new ControlApiOptions { Enabled = true, Port = port, BindAddress = "127.0.0.1", Token = token },
            _ => { });
        server.Start();
        return server;
    }

    private static async Task<ClientWebSocket> ConnectAsync(int port, CancellationToken cancellationToken)
    {
        var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), cancellationToken);
        return client;
    }

    private static async Task SendAsync(WebSocket socket, string payload, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
    }

    private static async Task<JsonElement> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new System.IO.MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return JsonDocument.Parse(message.ToArray()).RootElement.Clone();
    }

    /// <summary>Skips past pushed events to the reply for a request.</summary>
    private static async Task<JsonElement> ReceiveResponseAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var message = await ReceiveAsync(socket, cancellationToken);
            if (message.GetProperty("type").GetString() == "response") return message;
        }

        throw new InvalidOperationException("No response arrived.");
    }

    private static async Task<JsonElement> CallAsync(
        WebSocket socket,
        string payload,
        CancellationToken cancellationToken)
    {
        await SendAsync(socket, payload, cancellationToken);
        return await ReceiveResponseAsync(socket, cancellationToken);
    }

    [Fact]
    public async Task A_connecting_client_is_greeted_with_the_protocol_it_is_talking_to()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = await ConnectAsync(port, cancellation.Token);
        var ready = await ReceiveAsync(client, cancellation.Token);

        Assert.Equal("event", ready.GetProperty("type").GetString());
        Assert.Equal("api.ready", ready.GetProperty("event").GetString());
        Assert.Equal("RadioRelay", ready.GetProperty("data").GetProperty("name").GetString());
        Assert.False(ready.GetProperty("data").GetProperty("authRequired").GetBoolean());
    }

    [Fact]
    public async Task The_greeting_arrives_before_any_event_the_connection_itself_produces()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();

        // The client broadcasts its log lines, so connecting logs a line that is itself
        // an event. That event must not overtake the greeting.
        ControlApiServer? published = null;
        using var server = new ControlApiServer(
            surface,
            new ControlApiOptions { Enabled = true, Port = FreePort(), BindAddress = "127.0.0.1" },
            message => published?.PublishLog(message));
        published = server;
        server.Start();

        var port = new Uri(server.Endpoint).Port;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var client = await ConnectAsync(port, cancellation.Token);
            var first = await ReceiveAsync(client, cancellation.Token);
            Assert.Equal("api.ready", first.GetProperty("event").GetString());
        }
    }

    [Fact]
    public async Task A_command_sent_over_the_socket_changes_the_radio_and_answers()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = await ConnectAsync(port, cancellation.Token);

        var response = await CallAsync(
            client,
            """{"id":7,"command":"radio.setFrequency","params":{"radio":1,"frequency":305.125}}""",
            cancellation.Token);

        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.Equal(7, response.GetProperty("id").GetInt32());
        Assert.Equal(305.125f, response.GetProperty("result").GetProperty("radio").GetProperty("frequency").GetSingle());
        Assert.Equal(305.125f, surface.GetRadio(1).Frequency);
    }

    [Fact]
    public async Task Pushed_radio_state_reaches_subscribed_clients()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = await ConnectAsync(port, cancellation.Token);
        await ReceiveAsync(client, cancellation.Token); // api.ready

        surface.ApplyRadioUpdate(0, new RadioUpdate { VolumePercent = 42 });
        server.PublishRadios(surface.GetRadios());

        JsonElement pushed;
        do
        {
            pushed = await ReceiveAsync(client, cancellation.Token);
        }
        while (pushed.GetProperty("event").GetString() != "radios.changed");

        var radios = pushed.GetProperty("data").GetProperty("radios");
        Assert.Equal(42, radios[0].GetProperty("volumePercent").GetInt32());
    }

    [Fact]
    public async Task A_client_that_unsubscribes_stops_receiving_that_stream()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = await ConnectAsync(port, cancellation.Token);
        await ReceiveAsync(client, cancellation.Token); // api.ready

        await CallAsync(client, """{"command":"api.unsubscribe","params":{"events":["radios"]}}""", cancellation.Token);

        surface.ApplyRadioUpdate(0, new RadioUpdate { VolumePercent = 55 });
        server.PublishRadios(surface.GetRadios());
        server.PublishLog("marker");

        // The log line is still wanted, and must arrive without a radios push before it.
        var next = await ReceiveAsync(client, cancellation.Token);
        Assert.Equal("log.message", next.GetProperty("event").GetString());
    }

    [Fact]
    public async Task Repeated_publishes_of_identical_state_are_not_resent()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = await ConnectAsync(port, cancellation.Token);
        await ReceiveAsync(client, cancellation.Token); // api.ready

        surface.ApplyRadioUpdate(0, new RadioUpdate { VolumePercent = 60 });
        server.PublishRadios(surface.GetRadios());

        JsonElement first;
        do
        {
            first = await ReceiveAsync(client, cancellation.Token);
        }
        while (first.GetProperty("event").GetString() != "radios.changed");

        // Same state again, then a distinguishable log line behind it.
        server.PublishRadios(surface.GetRadios());
        await Task.Delay(300, cancellation.Token);
        server.PublishLog("marker");

        var next = await ReceiveAsync(client, cancellation.Token);
        Assert.Equal("log.message", next.GetProperty("event").GetString());
    }

    [Fact]
    public async Task An_unauthenticated_client_is_refused_until_it_presents_the_token()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port, token: "a-very-long-token-value");

        using var client = await ConnectAsync(port, cancellation.Token);
        var ready = await ReceiveAsync(client, cancellation.Token);
        Assert.True(ready.GetProperty("data").GetProperty("authRequired").GetBoolean());
        Assert.False(ready.GetProperty("data").GetProperty("authenticated").GetBoolean());

        var refused = await CallAsync(client, """{"command":"state.get"}""", cancellation.Token);
        Assert.False(refused.GetProperty("ok").GetBoolean());
        Assert.Equal("unauthorized", refused.GetProperty("error").GetProperty("code").GetString());

        var accepted = await CallAsync(
            client,
            """{"command":"api.authenticate","params":{"token":"a-very-long-token-value"}}""",
            cancellation.Token);
        Assert.True(accepted.GetProperty("ok").GetBoolean());

        var allowed = await CallAsync(client, """{"command":"state.get"}""", cancellation.Token);
        Assert.True(allowed.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task A_token_presented_during_the_handshake_authenticates_immediately()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port, token: "a-very-long-token-value");

        using var client = new ClientWebSocket();
        client.Options.SetRequestHeader("Authorization", "Bearer a-very-long-token-value");
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), cancellation.Token);

        var ready = await ReceiveAsync(client, cancellation.Token);
        Assert.True(ready.GetProperty("data").GetProperty("authenticated").GetBoolean());

        var response = await CallAsync(client, """{"command":"state.get"}""", cancellation.Token);
        Assert.True(response.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task A_browser_origin_cannot_reach_an_untokened_api()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = new ClientWebSocket();
        client.Options.SetRequestHeader("Origin", "https://example.invalid");

        await Assert.ThrowsAsync<WebSocketException>(() =>
            client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), cancellation.Token));
    }

    [Fact]
    public async Task A_dropped_controller_releases_anything_it_left_keyed()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        var client = await ConnectAsync(port, cancellation.Token);
        await CallAsync(
            client,
            """{"command":"radio.transmit","params":{"radio":0,"transmit":true}}""",
            cancellation.Token);
        Assert.True(surface.IsTransmitting(0));

        // Abort rather than close, standing in for a controller that crashes.
        client.Abort();
        client.Dispose();

        await WaitUntilAsync(() => !surface.IsTransmitting(0), cancellation.Token);
        Assert.False(surface.IsTransmitting(0));
    }

    [Fact]
    public async Task Stopping_the_server_closes_the_port()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        var server = StartServer(surface, out var port);

        using (var client = await ConnectAsync(port, cancellation.Token))
        {
            Assert.Equal(WebSocketState.Open, client.State);
        }

        server.Dispose();
        Assert.False(server.IsRunning);

        using var refused = new ClientWebSocket();
        await Assert.ThrowsAsync<WebSocketException>(() =>
            refused.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), cancellation.Token));
    }

    [Fact]
    public async Task A_malformed_message_is_answered_rather_than_closing_the_connection()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var client = await ConnectAsync(port, cancellation.Token);

        var response = await CallAsync(client, "{ this is not json", cancellation.Token);
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_message", response.GetProperty("error").GetProperty("code").GetString());

        // The session survives and keeps serving.
        var ping = await CallAsync(client, """{"command":"api.ping"}""", cancellation.Token);
        Assert.True(ping.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Several_controllers_can_drive_the_client_at_once()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var surface = new FakeRadioControlSurface();
        using var server = StartServer(surface, out var port);

        using var first = await ConnectAsync(port, cancellation.Token);
        using var second = await ConnectAsync(port, cancellation.Token);

        await CallAsync(
            first,
            """{"command":"radio.setVolume","params":{"radio":0,"volumePercent":10}}""",
            cancellation.Token);
        await CallAsync(
            second,
            """{"command":"radio.setVolume","params":{"radio":1,"volumePercent":20}}""",
            cancellation.Token);

        Assert.Equal(10, surface.GetRadio(0).VolumePercent);
        Assert.Equal(20, surface.GetRadio(1).VolumePercent);
        Assert.Equal(2, server.SessionCount);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition() && !cancellationToken.IsCancellationRequested)
            await Task.Delay(25, cancellationToken);
    }
}
