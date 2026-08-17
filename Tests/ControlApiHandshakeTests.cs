using RadioRelay.Client.Api;

namespace RadioRelay.Tests;

public class ControlApiHandshakeTests
{
    private const string SampleKey = "dGhlIHNhbXBsZSBub25jZQ==";

    private static string UpgradeRequest(string? extraHeaders = null, string target = "/") =>
        $"GET {target} HTTP/1.1\r\n" +
        "Host: 127.0.0.1:8765\r\n" +
        "Upgrade: websocket\r\n" +
        "Connection: Upgrade\r\n" +
        $"Sec-WebSocket-Key: {SampleKey}\r\n" +
        "Sec-WebSocket-Version: 13\r\n" +
        (extraHeaders ?? "") +
        "\r\n";

    private static ControlApiHandshakeRequest Parse(string requestText)
    {
        Assert.True(ControlApiHandshake.TryParse(requestText, out var request));
        return request!;
    }

    [Fact]
    public void Accept_key_matches_the_worked_example_from_rfc_6455()
    {
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", ControlApiHandshake.ComputeAcceptKey(SampleKey));
    }

    [Fact]
    public void A_well_formed_upgrade_is_accepted()
    {
        var result = ControlApiHandshake.Evaluate(Parse(UpgradeRequest()), new ControlApiHandshakePolicy(false, ""));

        Assert.True(result.Accepted);
        Assert.Equal(101, result.StatusCode);
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", result.AcceptKey);
    }

    [Fact]
    public void Header_names_are_matched_without_regard_to_case()
    {
        var request = Parse(
            "GET / HTTP/1.1\r\n" +
            "upgrade: WebSocket\r\n" +
            "CONNECTION: keep-alive, Upgrade\r\n" +
            $"sec-websocket-key: {SampleKey}\r\n" +
            "Sec-WebSocket-Version: 13\r\n\r\n");

        Assert.True(ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(false, "")).Accepted);
    }

    [Fact]
    public void A_plain_http_request_is_refused()
    {
        var request = Parse("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(false, ""));

        Assert.False(result.Accepted);
        Assert.Equal(400, result.StatusCode);
    }

    [Fact]
    public void An_older_websocket_version_is_refused()
    {
        var request = Parse(
            "GET / HTTP/1.1\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Key: {SampleKey}\r\n" +
            "Sec-WebSocket-Version: 8\r\n\r\n");

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(false, ""));

        Assert.False(result.Accepted);
        Assert.Equal(426, result.StatusCode);
    }

    [Fact]
    public void A_malformed_key_is_refused()
    {
        var request = Parse(
            "GET / HTTP/1.1\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Key: not-base64!\r\n" +
            "Sec-WebSocket-Version: 13\r\n\r\n");

        Assert.False(ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(false, "")).Accepted);
    }

    [Fact]
    public void A_browser_origin_is_refused_while_no_token_is_configured()
    {
        var request = Parse(UpgradeRequest("Origin: https://example.invalid\r\n"));

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(false, ""));

        Assert.False(result.Accepted);
        Assert.Equal(403, result.StatusCode);
    }

    [Fact]
    public void A_browser_origin_is_allowed_once_a_token_guards_the_api()
    {
        var request = Parse(UpgradeRequest("Origin: https://example.invalid\r\n"));

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(true, "s3cret-token-value"));

        Assert.True(result.Accepted);
        Assert.False(result.PreAuthenticated);
    }

    [Fact]
    public void A_bearer_token_in_the_handshake_authenticates_the_session_immediately()
    {
        var request = Parse(UpgradeRequest("Authorization: Bearer s3cret-token-value\r\n"));

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(true, "s3cret-token-value"));

        Assert.True(result.Accepted);
        Assert.True(result.PreAuthenticated);
    }

    [Fact]
    public void A_token_in_the_query_string_authenticates_pages_that_cannot_set_headers()
    {
        var request = Parse(UpgradeRequest(target: "/?token=s3cret-token-value"));

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(true, "s3cret-token-value"));

        Assert.True(result.PreAuthenticated);
    }

    [Fact]
    public void A_wrong_token_still_connects_but_stays_unauthenticated()
    {
        var request = Parse(UpgradeRequest("Authorization: Bearer wrong\r\n"));

        var result = ControlApiHandshake.Evaluate(request, new ControlApiHandshakePolicy(true, "s3cret-token-value"));

        Assert.True(result.Accepted);
        Assert.False(result.PreAuthenticated);
    }

    [Fact]
    public void The_query_string_is_kept_out_of_the_path()
    {
        var request = Parse(UpgradeRequest(target: "/control?token=abc"));

        Assert.Equal("/control", request.Path);
        Assert.Equal("token=abc", request.Query);
    }

    [Fact]
    public void Rejection_responses_are_well_formed_http()
    {
        const string reason = "Browser origins require a configured API token";

        var response = ControlApiHandshake.BuildRejectResponse(403, reason);

        Assert.StartsWith("HTTP/1.1 403 ", response);
        Assert.Contains($"Content-Length: {reason.Length}\r\n", response);
        Assert.Contains("Connection: close\r\n", response);
        Assert.EndsWith(reason, response);
    }

    [Fact]
    public void Tokens_are_compared_without_leaking_a_match_through_short_circuiting()
    {
        Assert.True(ControlApiAuthenticator.Matches("token-value", "token-value"));
        Assert.False(ControlApiAuthenticator.Matches("token-value", "token-valuX"));
        Assert.False(ControlApiAuthenticator.Matches("token-value", "token"));
        // A blank configured token never matches; callers gate on RequiresToken instead.
        Assert.False(ControlApiAuthenticator.Matches("", ""));
    }
}
