using System.Reflection;
using System.Windows.Forms;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;
using RadioRelay.Client.UI;

namespace RadioRelay.Tests;

public class TranscriptOverlayTests
{
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly DateTime Origin = new(2026, 8, 17, 14, 32, 0, DateTimeKind.Utc);

    private static RadioChannel Radio(string name, Color color) =>
        new() { Name = name, HudColor = color };

    private static CreateParams GetCreateParams(TranscriptOverlayForm overlay)
    {
        var property = typeof(TranscriptOverlayForm).GetProperty(
            "CreateParams",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TranscriptOverlayForm.CreateParams was not found.");
        return (CreateParams)property.GetValue(overlay)!;
    }

    private static TranscriptLine Line(
        long id,
        string speaker = "VIPER 1-1",
        string text = "Contact, two bandits.",
        bool pending = false,
        RadioChannel? channel = null,
        TranscriptSource source = TranscriptSource.RemoteRx,
        DateTime? created = null) => new()
        {
            Id = id,
            Speaker = speaker,
            Source = source,
            Channel = channel,
            Color = channel?.HudColor ?? TranscriptionService.LocalTransmitColor,
            Text = text,
            IsPending = pending,
            CreatedUtc = created ?? Origin
        };

    // --- window behaviour, mirroring the status bar's guarantees ---

    [Fact]
    public void The_overlay_is_click_through_and_hidden_from_alt_tab()
    {
        using var overlay = new TranscriptOverlayForm();

        var flags = GetCreateParams(overlay).ExStyle;

        Assert.Equal(WS_EX_TRANSPARENT, flags & WS_EX_TRANSPARENT);
        Assert.Equal(WS_EX_TOOLWINDOW, flags & WS_EX_TOOLWINDOW);
        Assert.Equal(WS_EX_NOACTIVATE, flags & WS_EX_NOACTIVATE);
    }

    [Fact]
    public void Edit_mode_takes_the_mouse_back_so_the_overlay_can_be_dragged()
    {
        using var overlay = new TranscriptOverlayForm();

        overlay.SetEditMode(true);

        Assert.Equal(0, GetCreateParams(overlay).ExStyle & WS_EX_TRANSPARENT);
    }

    [Fact]
    public void The_overlay_never_steals_focus_from_the_game()
    {
        using var overlay = new TranscriptOverlayForm();

        var property = typeof(TranscriptOverlayForm).GetProperty(
            "ShowWithoutActivation", BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.True((bool)property.GetValue(overlay)!);
        Assert.True(overlay.TopMost);
        Assert.False(overlay.ShowInTaskbar);
    }

    [Fact]
    public void The_overlay_starts_switched_off()
    {
        using var overlay = new TranscriptOverlayForm();

        Assert.False(overlay.OverlayEnabled);
        Assert.Null(overlay.SavedPosition);
    }

    [Fact]
    public void A_saved_position_round_trips()
    {
        using var overlay = new TranscriptOverlayForm();

        overlay.SetSavedPosition(400, 900);

        Assert.Equal(new Point(400, 900), overlay.SavedPosition);
    }

    [Fact]
    public void Clearing_a_saved_position_returns_to_automatic_placement()
    {
        using var overlay = new TranscriptOverlayForm();
        overlay.SetSavedPosition(400, 900);

        overlay.SetSavedPosition(null, null);

        Assert.Null(overlay.SavedPosition);
    }

    // --- line handling ---

    [Fact]
    public void A_pending_line_shows_the_speaker_and_a_placeholder()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.AddLine(Line(1, pending: true, text: ""));

        Assert.Equal(
            $"VIPER 1-1: {TranscriptOverlayForm.PendingPlaceholder}",
            Assert.Single(overlay.RenderedLinesForTest));
    }

    // The point of the pending row: the speaker appears immediately, then the words
    // replace it in place rather than arriving as a second line.
    [Fact]
    public void Finished_text_replaces_the_pending_line_rather_than_adding_one()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);
        overlay.AddLine(Line(1, pending: true, text: ""));

        overlay.AddLine(Line(1, text: "Contact, two bandits."));

        var line = Assert.Single(overlay.LinesForTest);
        Assert.False(line.IsPending);
        Assert.Equal("VIPER 1-1: Contact, two bandits.", Assert.Single(overlay.RenderedLinesForTest));
    }

    [Fact]
    public void A_pending_update_never_overwrites_text_that_already_arrived()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);
        overlay.AddLine(Line(1, pending: true, text: ""));
        overlay.AddLine(Line(1, text: "Contact, two bandits."));

        overlay.AddLine(Line(1, pending: true, text: ""));

        Assert.Equal("Contact, two bandits.", Assert.Single(overlay.LinesForTest).Text);
    }

    [Fact]
    public void Own_transmissions_are_marked_so_they_read_differently_from_incoming()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.AddLine(Line(1, speaker: "YOU", text: "Copy, engaging.",
            source: TranscriptSource.LocalTx));

        Assert.Equal("> YOU: Copy, engaging.", Assert.Single(overlay.RenderedLinesForTest));
    }

    [Fact]
    public void A_line_carries_the_colour_of_the_radio_it_arrived_on()
    {
        var radio = Radio("RADIO 2", Color.FromArgb(235, 160, 90));
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.AddLine(Line(1, channel: radio));

        Assert.Equal(radio.HudColor, Assert.Single(overlay.LinesForTest).Color);
    }

    [Fact]
    public void The_stack_keeps_only_the_most_recent_lines()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);
        overlay.SetLineLimits(maxLines: 3, holdSeconds: 6);

        for (int i = 1; i <= 6; i++) overlay.AddLine(Line(i, text: $"line {i}"));

        var lines = overlay.LinesForTest;
        Assert.Equal(3, lines.Count);
        Assert.Equal(new long[] { 4, 5, 6 }, lines.Select(l => l.Id).ToArray());
    }

    [Fact]
    public void Lowering_the_line_limit_trims_immediately()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);
        overlay.SetLineLimits(maxLines: 6, holdSeconds: 6);
        for (int i = 1; i <= 6; i++) overlay.AddLine(Line(i, text: $"line {i}"));

        overlay.SetLineLimits(maxLines: 2, holdSeconds: 6);

        Assert.Equal(new long[] { 5, 6 }, overlay.LinesForTest.Select(l => l.Id).ToArray());
    }

    [Fact]
    public void Line_limits_are_clamped_to_the_supported_range()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.SetLineLimits(maxLines: 999, holdSeconds: 6);

        Assert.Equal(TranscriptionOptions.MaxLinesLimit, overlay.MaxLinesForTest);
    }

    // A finished line with no text is a hallucination the filter already emptied.
    [Fact]
    public void An_empty_finished_line_is_not_shown()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.AddLine(Line(1, text: ""));

        Assert.Empty(overlay.LinesForTest);
    }

    [Fact]
    public void A_null_line_is_ignored()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.AddLine(null!);

        Assert.Empty(overlay.LinesForTest);
    }

    [Fact]
    public void Clearing_removes_every_line()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);
        overlay.AddLine(Line(1));
        overlay.AddLine(Line(2));

        overlay.Clear();

        Assert.Empty(overlay.LinesForTest);
    }

    // --- expiry, driven by the injected clock rather than by waiting ---

    [Fact]
    public void A_line_survives_its_hold_and_fade_window()
    {
        var now = Origin;
        using var overlay = new TranscriptOverlayForm(() => now);
        overlay.SetLineLimits(maxLines: 4, holdSeconds: 6);
        overlay.AddLine(Line(1, created: Origin));

        now = Origin.AddSeconds(6 + TranscriptOverlayForm.FadeSeconds - 0.1);
        overlay.ExpireLines();

        Assert.Single(overlay.LinesForTest);
    }

    [Fact]
    public void A_line_is_removed_once_it_has_finished_fading()
    {
        var now = Origin;
        using var overlay = new TranscriptOverlayForm(() => now);
        overlay.SetLineLimits(maxLines: 4, holdSeconds: 6);
        overlay.AddLine(Line(1, created: Origin));

        now = Origin.AddSeconds(6 + TranscriptOverlayForm.FadeSeconds + 0.1);
        overlay.ExpireLines();

        Assert.Empty(overlay.LinesForTest);
    }

    [Fact]
    public void Older_lines_expire_while_newer_ones_stay()
    {
        var now = Origin;
        using var overlay = new TranscriptOverlayForm(() => now);
        overlay.SetLineLimits(maxLines: 4, holdSeconds: 6);
        overlay.AddLine(Line(1, created: Origin));
        overlay.AddLine(Line(2, created: Origin.AddSeconds(5)));

        now = Origin.AddSeconds(9);
        overlay.ExpireLines();

        Assert.Equal(new long[] { 2 }, overlay.LinesForTest.Select(l => l.Id).ToArray());
    }

    [Fact]
    public void A_longer_hold_keeps_lines_on_screen_for_longer()
    {
        var now = Origin;
        using var overlay = new TranscriptOverlayForm(() => now);
        overlay.SetLineLimits(maxLines: 4, holdSeconds: 30);
        overlay.AddLine(Line(1, created: Origin));

        now = Origin.AddSeconds(20);
        overlay.ExpireLines();

        Assert.Single(overlay.LinesForTest);
    }

    [Fact]
    public void Expiring_an_empty_overlay_is_safe()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);

        overlay.ExpireLines();

        Assert.Empty(overlay.LinesForTest);
    }

    [Fact]
    public void Long_text_widens_the_overlay_but_not_past_its_maximum()
    {
        using var overlay = new TranscriptOverlayForm(() => Origin);
        var narrow = overlay.Width;

        overlay.AddLine(Line(1, text: new string('x', 400)));

        Assert.True(overlay.Width >= narrow);
        Assert.True(overlay.Width <= 720, $"overlay grew to {overlay.Width}px");
    }
}
