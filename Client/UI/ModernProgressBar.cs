using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RadioRelay.Client.UI
{
    /// <summary>
    /// Draws a dark determinate progress bar matching <see cref="ModernSlider"/>.
    /// The stock WinForms bar ignores the theme entirely.
    /// </summary>
    public sealed class ModernProgressBar : Control
    {
        private const int CornerRadius = 4;

        private double _fraction;

        public ModernProgressBar()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint,
                true);

            Height = 10;
            MinimumSize = new Size(40, 6);
            BackColor = Color.Transparent;
            TabStop = false;
        }

        /// <summary>Completion from 0 to 1; values outside are clamped.</summary>
        public double Fraction
        {
            get => _fraction;
            set
            {
                var clamped = Math.Clamp(value, 0d, 1d);
                if (Math.Abs(_fraction - clamped) < 0.0005) return;
                _fraction = clamped;
                Invalidate();
            }
        }

        public Color BarColor { get; set; } = Theme.AccentBlue;

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (var track = Theme.RoundedRect(ClientRectangle, CornerRadius))
            using (var trackBrush = new SolidBrush(Theme.SliderTrack))
                e.Graphics.FillPath(trackBrush, track);

            var filledWidth = (int)Math.Round(ClientSize.Width * _fraction);
            if (filledWidth > 0)
            {
                // Keep a rounded cap readable even at a couple of percent.
                filledWidth = Math.Max(filledWidth, CornerRadius * 2);
                filledWidth = Math.Min(filledWidth, ClientSize.Width);

                var bounds = new Rectangle(0, 0, filledWidth, ClientSize.Height);
                using var fill = Theme.RoundedRect(bounds, CornerRadius);
                using var fillBrush = new SolidBrush(BarColor);
                e.Graphics.FillPath(fillBrush, fill);
            }

            using var borderPen = new Pen(Theme.SoftBorder, 1f);
            using var border = Theme.RoundedRect(ClientRectangle, CornerRadius);
            e.Graphics.DrawPath(borderPen, border);
        }
    }
}
