using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Client.UI
{
    /// <summary>
    /// Shows the last few transmissions as subtitles over whatever is running.
    /// <para>
    /// Window plumbing follows <see cref="RadioStatusOverlayForm"/>: layered,
    /// click-through, topmost, never activating, draggable only in HUD edit mode.
    /// The differences are that lines stack, wrap, and expire.
    /// </para>
    /// </summary>
    public sealed class TranscriptOverlayForm : Form
    {
        /// <summary>Shown while an utterance is still being transcribed.</summary>
        public const string PendingPlaceholder = "…";

        private const int PaddingX = 14;
        private const int PaddingY = 10;
        private const int LineGap = 6;
        private const int ScreenMargin = 48;
        private const int CornerRadius = 8;
        private const int MinWidth = 420;
        private const int MaxWidth = 720;
        private const int SpeakerGap = 6;

        /// <summary>Seconds spent fading once a line's hold time has elapsed.</summary>
        public const double FadeSeconds = 1.5d;

        private const TextFormatFlags WrapFlags =
            TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        private const TextFormatFlags SingleLineFlags =
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int GWL_EXSTYLE = -20;

        private readonly List<TranscriptLine> _lines = new();
        private readonly object _lock = new();
        private readonly Func<DateTime> _clock;

        // Runs only while lines are on screen, so an idle overlay costs nothing.
        private readonly System.Windows.Forms.Timer _expiryTimer = new() { Interval = 100 };

        private int _maxLines = TranscriptionOptions.DefaultMaxLines;
        private double _holdSeconds = TranscriptionOptions.DefaultHoldSeconds;

        private Point? _anchor;
        private bool _editMode;
        private bool _overlayEnabled;
        private bool _dragging;
        private Point _dragOffset;

        /// <summary>Raised after the overlay is moved so its position can be persisted.</summary>
        public event Action? LayoutChanged;

        public TranscriptOverlayForm(Func<DateTime>? clock = null)
        {
            _clock = clock ?? (() => DateTime.UtcNow);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            // Sizing follows measured text, so framework rescaling would fight it.
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.CardBackground;
            Opacity = 0.80;
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            _expiryTimer.Tick += (_, _) => ExpireLines();
            Size = new Size(MinWidth, 40);
        }

        /// <summary>User-chosen top-left corner, or null while auto-placed.</summary>
        public Point? SavedPosition => _anchor;

        public bool OverlayEnabled => _overlayEnabled;

        protected override bool ShowWithoutActivation => true;

        // Create a layered, click-through tool window excluded from Alt+Tab.
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                // Edit mode needs the mouse, so hit testing stays on while dragging.
                if (!_editMode) cp.ExStyle |= WS_EX_TRANSPARENT;
                return cp;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        /// <summary>
        /// Adds a line, or replaces the pending one with the same id once its text
        /// arrives. Safe to call from any thread.
        /// </summary>
        public void AddLine(TranscriptLine line)
        {
            if (line == null) return;

            lock (_lock)
            {
                var existing = _lines.FindIndex(l => l.Id == line.Id);
                if (existing >= 0)
                {
                    // A finished line replaces its pending placeholder in place, keeping
                    // its position in the stack rather than jumping to the bottom.
                    if (line.IsPending) return;
                    _lines[existing] = line;
                }
                else
                {
                    // A finished line with no text is a filtered hallucination.
                    if (!line.IsPending && line.Text.Length == 0) return;
                    _lines.Add(line);
                    while (_lines.Count > _maxLines) _lines.RemoveAt(0);
                }
            }

            SafeInvoke(UpdateLayout);
        }

        /// <summary>Drops every line, e.g. when transcription is switched off.</summary>
        public void Clear()
        {
            lock (_lock) _lines.Clear();
            SafeInvoke(UpdateLayout);
        }

        public void SetLineLimits(int maxLines, double holdSeconds)
        {
            lock (_lock)
            {
                _maxLines = Math.Clamp(
                    maxLines, TranscriptionOptions.MinLines, TranscriptionOptions.MaxLinesLimit);
                _holdSeconds = Math.Clamp(
                    holdSeconds, TranscriptionOptions.MinHoldSeconds, TranscriptionOptions.MaxHoldSeconds);
                while (_lines.Count > _maxLines) _lines.RemoveAt(0);
            }

            SafeInvoke(UpdateLayout);
        }

        /// <summary>
        /// Shows or hides the overlay. Edit mode keeps a disabled overlay on screen so
        /// it can still be positioned.
        /// </summary>
        public void SetOverlayEnabled(bool enabled)
        {
            if (_overlayEnabled == enabled) return;
            _overlayEnabled = enabled;
            SafeInvoke(UpdateLayout);
        }

        /// <summary>Enables dragging; outside edit mode the overlay stays click-through.</summary>
        public void SetEditMode(bool enabled)
        {
            if (_editMode == enabled) return;
            _editMode = enabled;
            SafeInvoke(() =>
            {
                if (IsHandleCreated)
                {
                    int exStyle = GetWindowLong(Handle, GWL_EXSTYLE);
                    exStyle = enabled ? (exStyle & ~WS_EX_TRANSPARENT) : (exStyle | WS_EX_TRANSPARENT);
                    SetWindowLong(Handle, GWL_EXSTYLE, exStyle);
                }

                UpdateLayout();
            });
        }

        public void SetSavedPosition(int? x, int? y)
        {
            _anchor = x.HasValue && y.HasValue ? new Point(x.Value, y.Value) : null;
            SafeInvoke(UpdateLayout);
        }

        internal IReadOnlyList<TranscriptLine> LinesForTest
        {
            get { lock (_lock) return _lines.ToList(); }
        }

        internal IReadOnlyList<string> RenderedLinesForTest
        {
            get { lock (_lock) return _lines.Select(FormatLine).ToList(); }
        }

        internal int MaxLinesForTest => _maxLines;

        /// <summary>Speaker prefix plus body, as the overlay draws it.</summary>
        internal static string FormatLine(TranscriptLine line) =>
            $"{SpeakerLabel(line)} {(line.IsPending ? PendingPlaceholder : line.Text)}";

        private static string SpeakerLabel(TranscriptLine line) =>
            line.IsLocal ? $"> {line.Speaker}:" : $"{line.Speaker}:";

        /// <summary>
        /// Removes lines past their hold plus fade window. Public for tests so expiry
        /// can be driven by the injected clock rather than by waiting.
        /// </summary>
        internal void ExpireLines()
        {
            lock (_lock)
            {
                var now = _clock();
                _lines.RemoveAll(l => AgeSeconds(l, now) > _holdSeconds + FadeSeconds);
            }

            // Repaint unconditionally: surviving lines may only have moved further
            // into their fade, which still changes what is drawn.
            SafeInvoke(UpdateLayout);
        }

        private double AgeSeconds(TranscriptLine line, DateTime now) =>
            (now - line.CreatedUtc).TotalSeconds;

        /// <summary>1 while held, ramping to 0 across the fade.</summary>
        private float OpacityFor(TranscriptLine line, DateTime now)
        {
            var age = AgeSeconds(line, now);
            if (age <= _holdSeconds) return 1f;
            var faded = (age - _holdSeconds) / FadeSeconds;
            return (float)Math.Clamp(1d - faded, 0d, 1d);
        }

        private void UpdateLayout()
        {
            if (IsDisposed) return;

            List<TranscriptLine> snapshot;
            lock (_lock) snapshot = _lines.ToList();

            if (snapshot.Count == 0)
            {
                _expiryTimer.Stop();
                if (Visible && !_editMode) Hide();
                else if (_editMode) ApplyEditModePlaceholder();
                return;
            }

            if (!_expiryTimer.Enabled) _expiryTimer.Start();

            var size = Measure(snapshot);
            if (Size != size) Size = size;
            ApplyPosition();
            ApplyVisibility();
            Invalidate();
        }

        /// <summary>Keeps an empty overlay visible while positioning it.</summary>
        private void ApplyEditModePlaceholder()
        {
            var size = new Size(MinWidth, PaddingY * 2 + Theme.SubtitleFont.Height);
            if (Size != size) Size = size;
            ApplyPosition();
            ApplyVisibility();
            Invalidate();
        }

        private Size Measure(IReadOnlyList<TranscriptLine> lines)
        {
            var width = MinWidth;
            var bodyWidth = MaxWidth - PaddingX * 2;

            foreach (var line in lines)
            {
                var speaker = TextRenderer.MeasureText(
                    SpeakerLabel(line), Theme.SubtitleSpeakerFont, Size.Empty, SingleLineFlags);
                var body = TextRenderer.MeasureText(
                    BodyText(line), Theme.SubtitleFont, new Size(bodyWidth, 0), WrapFlags);
                var needed = PaddingX * 2 + speaker.Width + SpeakerGap + body.Width;
                width = Math.Max(width, Math.Min(MaxWidth, needed));
            }

            var height = PaddingY * 2;
            for (int i = 0; i < lines.Count; i++)
            {
                height += MeasureLineHeight(lines[i], width);
                if (i < lines.Count - 1) height += LineGap;
            }

            return new Size(width, height);
        }

        private int MeasureLineHeight(TranscriptLine line, int totalWidth)
        {
            var speakerWidth = TextRenderer.MeasureText(
                SpeakerLabel(line), Theme.SubtitleSpeakerFont, Size.Empty, SingleLineFlags).Width;
            var bodyWidth = Math.Max(40, totalWidth - PaddingX * 2 - speakerWidth - SpeakerGap);
            var body = TextRenderer.MeasureText(
                BodyText(line), Theme.SubtitleFont, new Size(bodyWidth, 0), WrapFlags);
            return Math.Max(Theme.SubtitleSpeakerFont.Height, body.Height);
        }

        private static string BodyText(TranscriptLine line) =>
            line.IsPending ? PendingPlaceholder : line.Text;

        private void ApplyPosition()
        {
            if (_anchor is { } anchor)
            {
                var area = Screen.FromPoint(anchor).WorkingArea;
                Location = new Point(
                    Math.Clamp(anchor.X, area.Left, Math.Max(area.Left, area.Right - Width)),
                    Math.Clamp(anchor.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
                return;
            }

            // Lower third and centred, the usual place for subtitles, and clear of the
            // status bar's default spot at the top of the screen.
            var primary = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(
                primary.Left + Math.Max(0, (primary.Width - Width) / 2),
                Math.Max(primary.Top, primary.Bottom - Height - primary.Height / 4 - ScreenMargin));
        }

        private void ApplyVisibility()
        {
            var shouldShow = _overlayEnabled || _editMode;
            if (shouldShow && !Visible) Show();
            else if (!shouldShow && Visible) Hide();
        }

        private void SafeInvoke(Action action)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateRoundedRegion();
        }

        private void UpdateRoundedRegion()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

            using var path = Theme.RoundedRect(ClientRectangle, CornerRadius);
            var oldRegion = Region;
            Region = new Region(path);
            oldRegion?.Dispose();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!_editMode || e.Button != MouseButtons.Left) return;

            _dragging = true;
            _dragOffset = e.Location;
            // Capture the mouse so fast drags cannot lose move or release events.
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;

            var cursor = Cursor.Position;
            _anchor = new Point(cursor.X - _dragOffset.X, cursor.Y - _dragOffset.Y);
            ApplyPosition();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;

            _dragging = false;
            Capture = false;
            ApplyPosition();
            _anchor = Location;
            LayoutChanged?.Invoke();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using var path = Theme.RoundedRect(ClientRectangle, CornerRadius);
            using var fillBrush = new SolidBrush(Theme.CardBackground);
            e.Graphics.FillPath(fillBrush, path);

            using var borderPen = new Pen(_editMode ? Theme.AccentBlue : Theme.Border, 1f)
            {
                DashStyle = _editMode ? DashStyle.Dash : DashStyle.Solid
            };
            e.Graphics.DrawPath(borderPen, path);

            List<TranscriptLine> snapshot;
            lock (_lock) snapshot = _lines.ToList();

            if (snapshot.Count == 0)
            {
                if (_editMode)
                {
                    TextRenderer.DrawText(
                        e.Graphics, "Subtitles appear here", Theme.SubtitleFont,
                        new Point(PaddingX, PaddingY), Theme.FaintText, SingleLineFlags);
                }

                return;
            }

            var now = _clock();
            var y = PaddingY;

            foreach (var line in snapshot)
            {
                var opacity = OpacityFor(line, now);
                var speakerLabel = SpeakerLabel(line);
                var speakerWidth = TextRenderer.MeasureText(
                    speakerLabel, Theme.SubtitleSpeakerFont, Size.Empty, SingleLineFlags).Width;

                // Fading toward the background rather than changing form opacity, so a
                // single old line can fade without dimming the newer ones with it.
                var speakerColor = Theme.Blend(Theme.CardBackground, line.Color, opacity);
                var bodyColor = Theme.Blend(
                    Theme.CardBackground,
                    line.IsPending ? Theme.MutedText : Theme.Text,
                    opacity);

                TextRenderer.DrawText(
                    e.Graphics, speakerLabel, Theme.SubtitleSpeakerFont,
                    new Point(PaddingX, y), speakerColor, SingleLineFlags);

                var bodyLeft = PaddingX + speakerWidth + SpeakerGap;
                var bodyWidth = Math.Max(40, Width - bodyLeft - PaddingX);
                var height = MeasureLineHeight(line, Width);

                TextRenderer.DrawText(
                    e.Graphics, BodyText(line), Theme.SubtitleFont,
                    new Rectangle(bodyLeft, y, bodyWidth, height), bodyColor, WrapFlags);

                y += height + LineGap;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _expiryTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
