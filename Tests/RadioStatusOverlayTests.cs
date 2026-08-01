using System.Reflection;
using System.Windows.Forms;
using RadioRelay.Client.Radio;
using RadioRelay.Client.UI;

namespace RadioRelay.Tests;

public class RadioStatusOverlayTests
{
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static List<RadioChannel> ThreeRadios()
    {
        var radios = new List<RadioChannel>
        {
            new() { Name = "RADIO 1" },
            new() { Name = "RADIO 2" },
            new() { Name = "RADIO 3" }
        };
        radios[0].ConfigurePresets(251.000f);
        radios[1].ConfigurePresets(305.000f);
        radios[2].ConfigurePresets(100.000f);
        return radios;
    }

    private static CreateParams GetCreateParams(RadioStatusOverlayForm overlay)
    {
        var property = typeof(RadioStatusOverlayForm).GetProperty(
            "CreateParams",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RadioStatusOverlayForm.CreateParams was not found.");
        return (CreateParams)property.GetValue(overlay)!;
    }

    [Fact]
    public void Status_line_lists_every_radio_in_the_requested_format()
    {
        var radios = ThreeRadios();
        using var overlay = new RadioStatusOverlayForm(radios);

        overlay.SetUserCount(radios[0], 3);
        overlay.SetUserCount(radios[1], 0);
        overlay.SetUserCount(radios[2], 12);

        Assert.Equal(
            "RADIO 1 CH1 251.000 3 u | RADIO 2 CH1 305.000 0 u | RADIO 3 CH1 100.000 12 u",
            overlay.StatusTextForTest);
    }

    [Fact]
    public void Status_line_follows_the_selected_channel_and_its_frequency()
    {
        var radios = ThreeRadios();
        radios[0].SelectChannel(4);
        radios[0].SetActiveFrequency(38.500f);
        using var overlay = new RadioStatusOverlayForm([radios[0]]);

        Assert.Equal("RADIO 1 CH4 38.500 0 u", overlay.StatusTextForTest);
    }

    [Fact]
    public void Status_line_uses_the_local_radio_name_when_one_is_set()
    {
        var radio = new RadioChannel { Name = "RADIO 1", LocalName = "Guard" };
        radio.ConfigurePresets(251.000f);
        using var overlay = new RadioStatusOverlayForm([radio]);

        Assert.StartsWith("Guard CH1", overlay.StatusTextForTest);
        Assert.DoesNotContain("RADIO 1", overlay.StatusTextForTest);
    }

    [Fact]
    public void Switched_off_radios_stay_listed_so_the_operator_sees_the_gap()
    {
        var radios = ThreeRadios();
        radios[1].IsPoweredOn = false;
        using var overlay = new RadioStatusOverlayForm(radios);

        Assert.Contains("RADIO 2 CH1 305.000 0 u", overlay.StatusTextForTest);
    }

    [Fact]
    public void A_user_count_update_is_reflected_without_rebuilding_the_overlay()
    {
        var radios = ThreeRadios();
        using var overlay = new RadioStatusOverlayForm(radios);

        overlay.SetUserCount(radios[0], 1);
        Assert.Contains("RADIO 1 CH1 251.000 1 u", overlay.StatusTextForTest);

        overlay.SetUserCount(radios[0], 7);
        Assert.Contains("RADIO 1 CH1 251.000 7 u", overlay.StatusTextForTest);
        Assert.DoesNotContain("1 u", overlay.StatusTextForTest);
    }

    [Fact]
    public void Overlay_width_grows_with_the_status_line_it_has_to_fit()
    {
        var radios = ThreeRadios();
        using var narrow = new RadioStatusOverlayForm([radios[0]]);
        using var wide = new RadioStatusOverlayForm(radios);

        Assert.True(wide.PreferredSizeForTest.Width > narrow.PreferredSizeForTest.Width);
        Assert.Equal(narrow.PreferredSizeForTest.Height, wide.PreferredSizeForTest.Height);
    }

    [Fact]
    public void Overlay_is_a_click_through_tool_window_until_it_is_being_positioned()
    {
        using var overlay = new RadioStatusOverlayForm(ThreeRadios());

        var idle = GetCreateParams(overlay);
        Assert.NotEqual(0, idle.ExStyle & WS_EX_TRANSPARENT);
        Assert.NotEqual(0, idle.ExStyle & WS_EX_TOOLWINDOW);
        Assert.NotEqual(0, idle.ExStyle & WS_EX_NOACTIVATE);

        overlay.SetEditMode(true);
        Assert.Equal(0, GetCreateParams(overlay).ExStyle & WS_EX_TRANSPARENT);

        overlay.SetEditMode(false);
        Assert.NotEqual(0, GetCreateParams(overlay).ExStyle & WS_EX_TRANSPARENT);
    }

    [Fact]
    public void Overlay_never_steals_focus_from_the_game()
    {
        using var overlay = new RadioStatusOverlayForm(ThreeRadios());
        var showWithoutActivation = typeof(RadioStatusOverlayForm).GetProperty(
            "ShowWithoutActivation",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(showWithoutActivation);
        Assert.True((bool)showWithoutActivation!.GetValue(overlay)!);
        Assert.True(overlay.TopMost);
    }

    [Fact]
    public void Position_stays_unset_until_the_bar_is_dragged_so_it_keeps_centring()
    {
        using var overlay = new RadioStatusOverlayForm(ThreeRadios());

        Assert.Null(overlay.SavedPosition);

        overlay.SetSavedPosition(400, 60);
        Assert.Equal(new Point(400, 60), overlay.SavedPosition);

        overlay.SetSavedPosition(null, null);
        Assert.Null(overlay.SavedPosition);
    }

    [Fact]
    public void Overlay_starts_hidden_so_the_saved_preference_decides_visibility()
    {
        using var overlay = new RadioStatusOverlayForm(ThreeRadios());

        Assert.False(overlay.OverlayEnabled);
        Assert.False(overlay.Visible);

        overlay.SetOverlayEnabled(true);
        Assert.True(overlay.OverlayEnabled);
        Assert.True(overlay.Visible);

        overlay.SetOverlayEnabled(false);
        Assert.False(overlay.Visible);
    }

    [Fact]
    public void Positioning_mode_reveals_a_hidden_bar_so_it_can_still_be_placed()
    {
        using var overlay = new RadioStatusOverlayForm(ThreeRadios());

        overlay.SetEditMode(true);
        Assert.True(overlay.Visible);
        Assert.False(overlay.OverlayEnabled);

        overlay.SetEditMode(false);
        Assert.False(overlay.Visible);
    }
}
