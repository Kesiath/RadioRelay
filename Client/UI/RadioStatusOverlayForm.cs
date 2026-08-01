using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.UI
{
    /// <summary>
    /// Displays one always-visible status line summarising every radio as
    /// <c>{name} CH{channel} {frequency} {users} u</c>, joined by
    /// <see cref="Separator"/>, in a click-through overlay.
    /// </summary>
    public sealed class RadioStatusOverlayForm : Form
    {
        /// <summary>
        /// Marks a coloured run of the status line by character offset, which a
        /// monospaced font turns back into an exact pixel offset.
        /// </summary>
        private readonly record struct TextSpan(int Start, string Text, Color Color);

        public const string Separator = " | ";

        private const int PaddingX = 12;
        private const int PaddingY = 6;
        private const int ScreenMargin = 16;
        private const int CornerRadius = 8;
        // Wide enough that per-character rounding error stays under a pixel.
        private const int CharWidthSampleLength = 32;

        private const TextFormatFlags LineFlags =
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int GWL_EXSTYLE = -20;

        private readonly IReadOnlyList<RadioChannel> _channels;
        private readonly Dictionary<RadioChannel, int> _userCounts = new();
        private readonly object _lock = new();

        private string _statusText = "";
        private List<TextSpan> _spans = new();
        private double _charWidth;
        private int _lineHeight;

        private Point? _anchor;
        private bool _editMode;
        // Stays hidden until the caller applies the saved preference, so the bar
        // never flashes at its default spot before its saved position lands.
        private bool _overlayEnabled;
        private bool _dragging;
        private Point _dragOffset;

        /// <summary>
        /// Raised after the bar is moved so its position can be persisted.
        /// </summary>
        public event Action? LayoutChanged;

        public RadioStatusOverlayForm(IReadOnlyList<RadioChannel> channels)
        {
            _channels = channels;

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

            MeasureFontMetrics();
            RefreshContent();
        }

        /// <summary>
        /// User-chosen top-left corner, or null while the bar is auto-placed.
        /// </summary>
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
        /// Updates the number of users on this radio's frequency/key group.
        /// Safe to call from any thread.
        /// </summary>
        public void SetUserCount(RadioChannel channel, int userCount)
        {
            lock (_lock)
            {
                _userCounts[channel] = Math.Max(0, userCount);
            }
            SafeInvoke(RefreshContent);
        }

        /// <summary>
        /// Rebuilds the status line after a rename, retune, or power change.
        /// Safe to call from any thread.
        /// </summary>
        public void RefreshContent() => SafeInvoke(UpdateLayout);

        /// <summary>
        /// Shows or hides the bar. Edit mode keeps a disabled bar on screen so it
        /// can still be positioned.
        /// </summary>
        public void SetOverlayEnabled(bool enabled)
        {
            if (_overlayEnabled == enabled) return;
            _overlayEnabled = enabled;
            RefreshContent();
        }

        /// <summary>
        /// Enables dragging; outside edit mode the bar stays click-through.
        /// </summary>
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
            RefreshContent();
        }

        internal string StatusTextForTest => _statusText;

        internal Size PreferredSizeForTest => MeasureLine(_statusText);

        private void MeasureFontMetrics()
        {
            var sample = new string('0', CharWidthSampleLength);
            var sampleSize = TextRenderer.MeasureText(sample, Theme.StatusOverlayFont, Size.Empty, LineFlags);
            _charWidth = (double)sampleSize.Width / CharWidthSampleLength;
            _lineHeight = sampleSize.Height;
        }

        /// <summary>
        /// Builds the status line and the coloured spans that paint it.
        /// </summary>
        private string BuildStatusText(out List<TextSpan> spans)
        {
            spans = new List<TextSpan>();
            var line = new StringBuilder();

            foreach (var channel in _channels)
            {
                if (line.Length > 0)
                {
                    spans.Add(new TextSpan(line.Length, Separator, Theme.Border));
                    line.Append(Separator);
                }

                int userCount;
                lock (_lock) { _userCounts.TryGetValue(channel, out userCount); }
                var poweredOn = channel.IsPoweredOn;

                var name = channel.DisplayName;
                spans.Add(new TextSpan(line.Length, name, poweredOn ? channel.HudColor : Theme.DisabledText));
                line.Append(name);

                var tuning = $" CH{channel.SelectedChannel} {channel.Frequency:0.000}";
                spans.Add(new TextSpan(line.Length, tuning, poweredOn ? Theme.Text : Theme.DisabledText));
                line.Append(tuning);

                var users = $" {userCount} u";
                spans.Add(new TextSpan(
                    line.Length,
                    users,
                    !poweredOn ? Theme.DisabledText : userCount > 0 ? Theme.AccentGreen : Theme.MutedText));
                line.Append(users);
            }

            return line.ToString();
        }

        private Size MeasureLine(string text) => new(
            PaddingX * 2 + (int)Math.Ceiling(text.Length * _charWidth),
            PaddingY * 2 + _lineHeight);

        private void UpdateLayout()
        {
            if (IsDisposed) return;

            _statusText = BuildStatusText(out var spans);
            _spans = spans;

            if (_statusText.Length == 0)
            {
                if (Visible) Hide();
                return;
            }

            var size = MeasureLine(_statusText);
            if (Size != size) Size = size;
            ApplyPosition();
            ApplyVisibility();
            Invalidate();
        }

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

            // Stay centred at the top of the primary screen until dragged, so a
            // wider line from renames or new counts does not drift off centre.
            var primary = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(
                primary.Left + Math.Max(0, (primary.Width - Width) / 2),
                primary.Top + ScreenMargin);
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

            foreach (var span in _spans)
            {
                var x = PaddingX + (int)Math.Round(span.Start * _charWidth);
                TextRenderer.DrawText(
                    e.Graphics,
                    span.Text,
                    Theme.StatusOverlayFont,
                    new Point(x, PaddingY),
                    span.Color,
                    LineFlags);
            }
        }
    }
}
