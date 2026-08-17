using RadioRelay.Client;
using RadioRelay.Client.Api;

namespace RadioRelay.Tests;

public class ControlApiOptionsTests
{
    [Fact]
    public void The_api_is_off_and_loopback_only_by_default()
    {
        var options = new ControlApiOptions();

        Assert.False(options.Enabled);
        Assert.Equal("127.0.0.1", options.BindAddress);
        Assert.Equal(8765, options.Port);
        Assert.Equal("", options.Token);
    }

    [Fact]
    public void Loopback_needs_no_token()
    {
        var validation = new ControlApiOptions { Enabled = true }.Validate();

        Assert.True(validation.IsValid);
        Assert.True(validation.IsLoopback);
        Assert.False(validation.RequiresToken);
    }

    [Fact]
    public void A_token_switches_authentication_on_even_for_loopback()
    {
        var validation = new ControlApiOptions { Enabled = true, Token = "any-token" }.Validate();

        Assert.True(validation.IsValid);
        Assert.True(validation.RequiresToken);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("any")]
    [InlineData("192.168.1.20")]
    public void Listening_beyond_loopback_without_a_strong_token_is_a_configuration_error(string bindAddress)
    {
        var validation = new ControlApiOptions { Enabled = true, BindAddress = bindAddress }.Validate();

        Assert.False(validation.IsValid);
        Assert.Contains("token", validation.Error);
    }

    [Fact]
    public void A_short_token_does_not_qualify_a_network_listener()
    {
        var validation = new ControlApiOptions
        {
            Enabled = true,
            BindAddress = "0.0.0.0",
            Token = "short"
        }.Validate();

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void A_long_token_qualifies_a_network_listener()
    {
        var validation = new ControlApiOptions
        {
            Enabled = true,
            BindAddress = "0.0.0.0",
            Token = ControlApiAuthenticator.GenerateToken()
        }.Validate();

        Assert.True(validation.IsValid);
        Assert.False(validation.IsLoopback);
        Assert.True(validation.RequiresToken);
    }

    [Fact]
    public void Generated_tokens_are_long_enough_for_a_network_listener()
    {
        var token = ControlApiAuthenticator.GenerateToken();

        Assert.True(token.Length >= ControlApiOptions.MinimumRemoteTokenLength);
        Assert.NotEqual(token, ControlApiAuthenticator.GenerateToken());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public void An_impossible_port_is_reported(int port)
    {
        var validation = new ControlApiOptions { Enabled = true, Port = port }.Validate();

        Assert.False(validation.IsValid);
        Assert.Contains("port", validation.Error);
    }

    [Fact]
    public void A_bind_address_that_is_not_an_address_is_reported()
    {
        var validation = new ControlApiOptions { Enabled = true, BindAddress = "not-a-host" }.Validate();

        Assert.False(validation.IsValid);
        Assert.Contains("bind address", validation.Error);
    }

    [Fact]
    public void Localhost_resolves_to_loopback()
    {
        var validation = new ControlApiOptions { Enabled = true, BindAddress = "localhost" }.Validate();

        Assert.True(validation.IsValid);
        Assert.True(validation.IsLoopback);
    }

    [Fact]
    public void Wildcard_binds_are_described_with_a_reachable_loopback_url()
    {
        var options = new ControlApiOptions
        {
            Enabled = true,
            BindAddress = "0.0.0.0",
            Port = 9100,
            Token = ControlApiAuthenticator.GenerateToken()
        };

        Assert.Equal("ws://127.0.0.1:9100/", options.DescribeEndpoint());
    }

    [Fact]
    public void Cloning_leaves_the_original_untouched()
    {
        var options = new ControlApiOptions { Enabled = true, Port = 9000 };

        var clone = options.Clone();
        clone.Port = 9001;

        Assert.Equal(9000, options.Port);
        Assert.Equal(9001, clone.Port);
    }
}

public class ClientCommandLineSettingsTests
{
    [Fact]
    public void No_arguments_leave_the_saved_options_alone()
    {
        var settings = ClientCommandLineSettings.Parse(System.Array.Empty<string>());

        Assert.False(settings.HasApiOverrides);

        var saved = new ControlApiOptions { Enabled = true, Port = 9000 };
        var applied = settings.ApplyTo(saved);

        Assert.True(applied.Enabled);
        Assert.Equal(9000, applied.Port);
    }

    [Fact]
    public void The_api_flag_switches_the_api_on_for_this_run()
    {
        var applied = ClientCommandLineSettings.Parse(new[] { "--api" }).ApplyTo(new ControlApiOptions());

        Assert.True(applied.Enabled);
        Assert.Equal(ControlApiOptions.DefaultPort, applied.Port);
    }

    [Fact]
    public void The_no_api_flag_switches_off_an_api_enabled_in_settings()
    {
        var applied = ClientCommandLineSettings.Parse(new[] { "--no-api" })
            .ApplyTo(new ControlApiOptions { Enabled = true });

        Assert.False(applied.Enabled);
    }

    [Fact]
    public void A_port_given_as_a_separate_argument_implies_the_api_is_wanted()
    {
        var applied = ClientCommandLineSettings.Parse(new[] { "--api-port", "9100" }).ApplyTo(new ControlApiOptions());

        Assert.True(applied.Enabled);
        Assert.Equal(9100, applied.Port);
    }

    [Fact]
    public void A_port_given_with_an_equals_sign_works_the_same_way()
    {
        var applied = ClientCommandLineSettings.Parse(new[] { "--api-port=9100" }).ApplyTo(new ControlApiOptions());

        Assert.True(applied.Enabled);
        Assert.Equal(9100, applied.Port);
    }

    [Fact]
    public void A_bind_address_and_token_can_be_supplied_together()
    {
        var applied = ClientCommandLineSettings
            .Parse(new[] { "--api-bind", "0.0.0.0", "--api-token", "a-very-long-token-value" })
            .ApplyTo(new ControlApiOptions());

        Assert.True(applied.Enabled);
        Assert.Equal("0.0.0.0", applied.BindAddress);
        Assert.Equal("a-very-long-token-value", applied.Token);
        Assert.True(applied.Validate().IsValid);
    }

    [Fact]
    public void An_explicit_off_switch_beats_the_other_api_arguments()
    {
        var applied = ClientCommandLineSettings.Parse(new[] { "--api-port", "9100", "--api=false" })
            .ApplyTo(new ControlApiOptions());

        Assert.False(applied.Enabled);
        Assert.Equal(9100, applied.Port);
    }

    [Fact]
    public void Unrecognised_arguments_are_reported_rather_than_swallowed()
    {
        var settings = ClientCommandLineSettings.Parse(new[] { "--api", "--frobnicate" });

        Assert.True(settings.ApiEnabled);
        Assert.Equal(new[] { "--frobnicate" }, settings.UnknownArguments);
    }

    [Fact]
    public void A_port_that_is_not_a_number_is_reported_instead_of_applied()
    {
        var settings = ClientCommandLineSettings.Parse(new[] { "--api-port", "abc" });

        Assert.Null(settings.ApiPort);
        Assert.NotEmpty(settings.UnknownArguments);
    }
}
