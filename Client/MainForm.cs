using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using RadioRelay.Client.Api;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Client.AudioEngineNs;
using RadioRelay.Client.Input;
using RadioRelay.Client.Networking;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;
using RadioRelay.Client.UI;
using RadioRelay.Shared.Diagnostics;
using RadioRelay.Shared.Protocol;

namespace RadioRelay.Client
{
    public partial class MainForm : ModernWindowForm
    {
        private class RadioRow
        {
            public required RadioChannel Channel;
            public required TextBox NameBox;
            public required DarkComboBox ChannelBox;
            public required TextBox ChannelNameBox;
            public required NumericTextBox Freq;
            public required ModernSlider Vol;
            public required DarkComboBox Ear;
            public required TextBox Passcode;
            public required Button PttPrimaryButton;
            public required Label PttPrimaryLabel;
            public required Button PttSecondaryButton;
            public required Label PttSecondaryLabel;
            public required Button ColorButton;
            public required Button PowerButton;
            public required Label UserCountLabel;
            public required Panel Rail;
            public required Label StatusBadge;
            public required Label VolumeValueLabel;
            public required Label EncryptStateLabel;
            public bool ApplyingPreset;
            // Kept alongside the label so the control API can report the raw count.
            public int UserCount;
        }

        private sealed class DarkInputHost : Panel
        {
            private bool _childFocused;

            public bool ShowBorder { get; set; } = true;

            public bool ChildFocused
            {
                get => _childFocused;
                set
                {
                    if (_childFocused == value) return;
                    _childFocused = value;
                    Invalidate();
                }
            }

            public DarkInputHost()
            {
                // Let the host own the field background and border.
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw |
                    ControlStyles.Opaque |
                    ControlStyles.UserPaint,
                    true);

                BackColor = Theme.CardBackground;
                Margin = Padding.Empty;
                MinimumSize = new Size(1, 26);
                TabStop = false;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

                // Keep the shape inside the host to avoid native child clipping.
                var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    return;

                using var path = Theme.RoundedRect(bounds, 6);
                using var fieldBrush = new SolidBrush(Theme.FieldBackground);
                e.Graphics.FillPath(fieldBrush, path);

                if (!ShowBorder)
                    return;

                using var pen = new Pen(ChildFocused ? Theme.AccentBlue : Theme.Border, ChildFocused ? 1.5f : 1f)
                {
                    Alignment = System.Drawing.Drawing2D.PenAlignment.Inset
                };
                e.Graphics.DrawPath(pen, path);
            }
        }



        private readonly AppSettings _settings;
        private readonly List<RadioChannel> _channels;

        private AudioEngine? _audioEngine;
        private RelayClient? _relayClient;
        private readonly object _relayClientCallbackLock = new();
        private readonly PttInputManager _pttInput = new();
        private readonly Dictionary<RadioChannel, System.Threading.Timer> _pttReleaseTimers = new();
        private readonly Dictionary<RadioChannel, long> _pttReleaseGenerations = new();
        private readonly object _pttReleaseTimerLock = new();
        private int _pttReleaseDelayMs = 200;

        private readonly TransmissionOverlayForm _overlay;
        private readonly IcpOverlayForm _icpOverlay;
        private readonly RadioStatusOverlayForm _statusOverlay;
        private readonly TranscriptOverlayForm _transcriptOverlay;
        private readonly WhisperModelStore _modelStore = new();
        // Created only when subtitles are switched on, so the feature costs nothing off.
        private TranscriptionService? _transcription;
        private CommsRecorder? _commsRecorder;
        private bool _subtitlesStarting;
        private readonly Guid _identity = Guid.NewGuid();
        private bool _hudEditMode;
        private bool _connectionEstablished;
        private bool _controlLockEnabled;
        private readonly CancellationTokenSource _updateCheckCancellation = new();
        private string? _availableUpdateUrl;
        private bool _updateCheckStarted;

        private readonly TextBox _serverBox = new() { Text = "127.0.0.1" };
        private readonly NumericTextBox _portBox = new() { Minimum = 1, Maximum = 65535, Value = 5060 };
        private readonly TextBox _serverPasswordBox = new() { Text = "", Width = 120, UseSystemPasswordChar = true };
        private readonly ModernButton _connectButton = new() { Text = "Connect", Emphasized = true, BackColor = Theme.AccentBlue, ForeColor = Color.White };
        private readonly TextBox _callsignBox = new() { Text = "", MaxLength = 20 };
        private readonly Label _statusLabel = new() { Text = "Disconnected", AutoSize = true, ForeColor = Theme.AccentRed };
        private readonly Label _serverUserCountLabel = new() { Text = "0 users", AutoSize = true, ForeColor = Theme.MutedText };
        private readonly MembershipToolTip _membershipToolTip = new();
        private readonly Label _versionLabel = new() { Text = ApplicationVersion.DisplayName, AutoSize = true, ForeColor = Theme.MutedText };
        private readonly NumericTextBox _pttReleaseDelayBox = new() { Minimum = 0, Maximum = 2000, Value = 200, Width = 70 };

        private readonly DarkComboBox _inputDeviceBox = new() { DropDownWidth = 360 };
        private readonly DarkComboBox _outputDeviceBox = new() { DropDownWidth = 360 };
        private readonly DarkComboBox _passthroughDeviceBox = new() { DropDownWidth = 360 };
        private readonly DarkComboBox _applicationAmbienceBox = new() { DropDownWidth = 520 };
        private readonly ModernSlider _applicationAmbienceGainSlider = new() { Minimum = 0, Maximum = 100, Value = 38 };
        private readonly ModernSlider _passthroughVolumeSlider = new() { Minimum = 0, Maximum = 300, Value = 100 };
        private readonly ModernButton _testMicButton = new() { Text = "Test Mic" };
        private readonly ModernSlider _inputGainSlider = new() { Minimum = 0, Maximum = 300, Value = 100 };
        private readonly ModernSlider _inputClickVolSlider = new() { Minimum = 0, Maximum = 300, Value = 100 };
        private readonly ModernSlider _talkOverVolSlider = new() { Minimum = 0, Maximum = 300, Value = 100 };
        private readonly ModernSlider _outputClickVolSlider = new() { Minimum = 0, Maximum = 300, Value = 100 };

        private readonly ModernButton _hudLayoutButton = new() { Text = "Customize HUD" };
        private readonly ModernButton _statusBarButton = new() { Text = "Hide Status Bar" };
        private readonly ModernButton _subtitlesButton = new() { Text = "Subtitles Off" };
        private readonly ModernButton _recordButton = new() { Text = "Record Off", Enabled = false };
        private readonly ModernButton _icpBindingButton = new() { Text = "ICP Unbound" };
        private readonly ModernButton _bindingsButton = new() { Text = "Bindings" };
        private readonly ModernButton _controlLockButton = new() { Text = "Lock Controls" };
        private readonly ModernButton _exportSettingsButton = new() { Text = "Export Settings" };
        private readonly ModernButton _importSettingsButton = new() { Text = "Import Settings" };

        private readonly ListBox _logBox = new() { IntegralHeight = false };
        private readonly TableLayoutPanel _page = new() { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly ModernScrollHost _scrollHost = new()
        {
            Dock = DockStyle.Fill,
            MinimumContentWidth = MainFormLayoutPolicy.MaxContentWidth,
            MaximumContentWidth = MainFormLayoutPolicy.MaxContentWidth,
            ContentPadding = new Padding(
                MainFormLayoutPolicy.HorizontalMargin,
                14,
                MainFormLayoutPolicy.HorizontalMargin,
                MainFormLayoutPolicy.HorizontalMargin)
        };
        private readonly RadioActivityTracker _activityTracker = new();
        private bool _layoutInProgress;
        private bool _initialDpiSizeApplied;
        private bool _refreshingApplicationAmbience;

        private readonly List<RadioRow> _radioRows = new();
        // Keyed by catalog action id so bindings survive radio and channel renames.
        private readonly Dictionary<string, HotkeyAction> _hotkeyActions;

        // Use local aliases for shared layout policy values.
        private const int PreferredWindowWidth = MainFormLayoutPolicy.FixedWindowWidth;
        private const int PreferredWindowHeight = MainFormLayoutPolicy.FixedWindowHeight;
        private const int PreferredContentWidth = MainFormLayoutPolicy.MaxContentWidth;
        private const int CardPadding = 18;
        private const int Gap = 8;
        private const int FieldCaptionHeight = 16;
        private const int SafeRightMargin = 0;
        private const int RailWidth = 4;
        private const int CompactRadioCardHeight = MainFormLayoutPolicy.RadioCardHeight;
        private const int TopCardHeight = MainFormLayoutPolicy.ConnectionStripHeight;
        private const int ToolbarCardHeight = MainFormLayoutPolicy.OperationsStripHeight;
        private const int LogCardHeight = MainFormLayoutPolicy.LogHeight;

        public MainForm() : this(null)
        {
        }

        public MainForm(ClientCommandLineSettings? commandLine)
        {
            _settings = AppSettings.Load();
            // Command-line switches override the saved API options for this run only.
            var parsedCommandLine = commandLine ?? ClientCommandLineSettings.Parse(null);
            _commandLineWarnings = parsedCommandLine.UnknownArguments;
            // A settings file can carry an explicit null here; fall back to defaults.
            _controlApiOptions = parsedCommandLine.ApplyTo(_settings.ControlApi ??= new ControlApiOptions());
            _channels = BuildChannelsFromSettings();
            _hotkeyActions = HotkeyActionCatalog.Build(_channels).ToDictionary(action => action.Id, StringComparer.Ordinal);
            _overlay = new TransmissionOverlayForm(_channels);
            _icpOverlay = new IcpOverlayForm(_channels);
            _statusOverlay = new RadioStatusOverlayForm(_channels);
            _transcriptOverlay = new TranscriptOverlayForm();
            _settings.Transcription ??= new TranscriptionOptions();

            Text = ApplicationVersion.DisplayName;
            TitleBar.Title = "RadioRelay";
            TitleBar.Subtitle = ApplicationVersion.Current;
            TitleBar.MaximizeAvailable = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            MaximizeBox = false;
            CanResizeHorizontally = false;
            StartPosition = FormStartPosition.CenterScreen;
            Width = PreferredWindowWidth;
            Height = PreferredWindowHeight;
            MinimumSize = new Size(PreferredWindowWidth, MainFormLayoutPolicy.MinimumWindowHeight);
            MaximumSize = new Size(PreferredWindowWidth, MainFormLayoutPolicy.MaximumWindowHeight);
            AutoScroll = false;
            Font = Theme.BodyFont;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

            ContentHost.Controls.Add(_scrollHost);
            BuildUi();
            WireEvents();
            ApplySavedGlobalSettings();
            ApplySavedRadioPower();
            ApplySavedPttBindings();
            ApplySavedActionBindings();
        }

        private void ApplySavedRadioPower()
        {
            foreach (var row in _radioRows)
            {
                ApplyRadioPowerState(row);
            }
        }

        private List<RadioChannel> BuildChannelsFromSettings()
        {
            var defaults = new List<RadioChannel>
            {
                CreateDefaultRadio("RADIO 1", 251.000f, Color.FromArgb(90, 160, 235)),
                CreateDefaultRadio("RADIO 2", 305.000f, Color.FromArgb(180, 120, 235)),
                CreateDefaultRadio("RADIO 3", 100.000f, Color.FromArgb(90, 210, 170))
            };

            foreach (var ch in defaults)
            {
                ApplySavedRadioSettings(ch);
            }
            return defaults;
        }

        private static RadioChannel CreateDefaultRadio(string name, float frequency, Color hudColor)
        {
            var channel = new RadioChannel { Name = name, HudColor = hudColor };
            channel.ConfigurePresets(frequency);
            return channel;
        }

        private void ApplySavedRadioSettings(RadioChannel ch)
        {
            // Migrate the renamed third radio from its prior INTERCOM entry.
            var saved = _settings.Radios.Find(r => r.Name == ch.Name)
                ?? (ch.Name == "RADIO 3" ? _settings.Radios.Find(r => r.Name == "INTERCOM") : null);
            if (saved == null) return;
            ch.LocalName = saved.LocalName;
            ch.ConfigurePresets(
                ch.DefaultFrequency,
                saved.SelectedChannel,
                (saved.Channels ?? new List<RadioPresetSettings>()).Select(channel => new RadioPreset
                {
                    Channel = channel.Channel,
                    Name = channel.Name,
                    Frequency = channel.Frequency,
                    Passcode = channel.Passcode
                }),
                legacyFrequency: saved.Frequency,
                legacyPasscode: saved.Passcode);
            ch.Volume = Math.Clamp(saved.Volume, 0f, RadioChannel.MaxReceiveVolume);
            ch.IsPoweredOn = saved.PoweredOn;
            ch.Ear = saved.Ear;
            ch.HudColor = Color.FromArgb(saved.HudColorArgb);
            if (saved.HudX.HasValue && saved.HudY.HasValue)
                ch.HudPosition = new Point(saved.HudX.Value, saved.HudY.Value);
        }

        private void ApplySavedRadioSettingsToExistingChannels()
        {
            foreach (var ch in _channels) ApplySavedRadioSettings(ch);
        }

        // Theming helpers.

        private void AddPageRow(Control control, int bottomMargin = 10)
        {
            control.Margin = new Padding(0, 0, 0, bottomMargin);
            _page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _page.Controls.Add(control, 0, _page.RowCount++);
        }

        internal static float GetRadioNameFontSize(string text, int availableWidth)
        {
            const float minimumSize = 4f;
            const int textBoxInsetAndCaret = 14;
            var normalSize = Theme.RadioTitleFont.Size;
            if (string.IsNullOrEmpty(text) || availableWidth <= 0) return normalSize;

            var safeWidth = Math.Max(1, availableWidth - textBoxInsetAndCaret);

            var measuredWidth = TextRenderer.MeasureText(
                text,
                Theme.RadioTitleFont,
                Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            if (measuredWidth <= safeWidth) return normalSize;

            var size = Math.Clamp(normalSize * safeWidth / measuredWidth, minimumSize, normalSize);
            while (size > minimumSize)
            {
                using var candidate = new Font(
                    Theme.RadioTitleFont.FontFamily,
                    size,
                    Theme.RadioTitleFont.Style,
                    GraphicsUnit.Point);
                var candidateWidth = TextRenderer.MeasureText(
                    text,
                    candidate,
                    Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                if (candidateWidth <= safeWidth) return size;
                size = Math.Max(minimumSize, size - 0.25f);
            }

            return minimumSize;
        }

        private static void FitRadioNameFont(TextBox nameBox)
        {
            var availableWidth = Math.Max(1, nameBox.ClientSize.Width - 2);
            var size = GetRadioNameFontSize(nameBox.Text, availableWidth);
            if (Math.Abs(nameBox.Font.Size - size) < 0.05f) return;

            var previousFont = nameBox.Font;
            nameBox.Font = Math.Abs(size - Theme.RadioTitleFont.Size) < 0.05f
                ? Theme.RadioTitleFont
                : new Font(Theme.RadioTitleFont.FontFamily, size, Theme.RadioTitleFont.Style, GraphicsUnit.Point);

            if (!ReferenceEquals(previousFont, Theme.RadioTitleFont)) previousFont.Dispose();
        }

        private Panel CreateStrip(int height)
        {
            var strip = new TableLayoutPanel
            {
                Height = height,
                Width = _page.Width,
                BackColor = Theme.CardBackground,
                ColumnCount = 1,
                RowCount = 1,
                Padding = new Padding(14, 10, 14, 10)
            };
            strip.Paint += PaintBorder;
            return strip;
        }

        private Panel CreateRadioCard(RadioChannel channel, out TableLayoutPanel body, out Label statusBadge, out Panel rail, out Label userCountHeaderLabel)
        {
            var card = new ModernPanel
            {
                Width = _page.Width,
                Height = CompactRadioCardHeight,
                FillColor = Theme.CardBackground,
                BorderColor = Theme.Border,
                CornerRadius = 12,
                Padding = new Padding(CardPadding, 10, CardPadding, 10)
            };

            rail = new Panel
            {
                Dock = DockStyle.Right,
                Width = RailWidth,
                BackColor = Theme.SoftBorder,
                Margin = new Padding(0)
            };
            card.Controls.Add(rail);

            body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                Padding = Padding.Empty
            };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.Controls.Add(body);
            rail.BringToFront();

            userCountHeaderLabel = new Label
            {
                Text = PresenceDisplay.FormatCount(0),
                AutoSize = false,
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                ForeColor = Theme.MutedText,
                Font = Theme.SmallMonoFont,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0)
            };

            statusBadge = CreateBadge("IDLE", Theme.FaintText, Theme.SoftBorder);
            return card;
        }

        private static Label CreateBadge(string text, Color foreColor, Color borderColor)
        {
            return new StatusBadge
            {
                Text = text,
                Width = MainFormLayoutPolicy.RadioActivityBadgeWidth,
                Height = 24,
                ForeColor = foreColor,
                BackColor = borderColor,
                Font = Theme.SmallMonoFont,
                Padding = new Padding(6, 2, 6, 2),
                Margin = new Padding(0)
            };
        }

        private static Label CreateFieldLabel(string text) => new()
        {
            Text = text.ToUpperInvariant(),
            AutoSize = true,
            ForeColor = Theme.HeaderText,
            Font = Theme.SmallMonoFont,
            Margin = new Padding(0, 0, 0, 3)
        };

        private static Label CreateLabel(string text, int x = 0, int y = 0, bool muted = false) => new()
        {
            Text = text,
            Left = x,
            Top = y,
            AutoSize = true,
            ForeColor = muted ? Theme.MutedText : Theme.Text,
            Font = Theme.BodyFont
        };

        private static void PaintBorder(object? sender, PaintEventArgs e)
        {
            if (sender is not Control c) return;
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
        }

        private static void StyleField(Control c)
        {
            c.BackColor = Theme.FieldBackground;
            c.ForeColor = Theme.Text;
            c.Font = Theme.MonoFont;
        }

        private static void StyleCompactInput(Control c)
        {
            StyleField(c);
            c.Margin = Padding.Empty;
            c.Dock = DockStyle.None;
            // Let only the host calculate child bounds.
            c.Anchor = AnchorStyles.None;

            if (c is TextBox textBox)
            {
                // Draw text in the custom host to avoid native border clipping.
                textBox.BorderStyle = BorderStyle.None;
                textBox.Multiline = false;
            }
            else if (c is ComboBox combo)
            {
                combo.BackColor = Theme.FieldBackground;
                combo.ForeColor = Theme.Text;
                combo.FlatStyle = FlatStyle.Flat;
                combo.IntegralHeight = false;
                combo.ItemHeight = Math.Max(combo.ItemHeight, 16);
                combo.Margin = new Padding(0);
            }
            else if (c is DarkComboBox darkCombo)
            {
                darkCombo.BackColor = Theme.FieldBackground;
                darkCombo.ForeColor = Theme.Text;
                darkCombo.Margin = new Padding(0);
            }
        }

        private static Panel CreateCompactInputHost(Control control)
        {
            StyleCompactInput(control);

            var host = new DarkInputHost
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.CardBackground,
                Margin = Padding.Empty,
                ShowBorder = true,
                Padding = control is ComboBox or DarkComboBox
                    ? new Padding(8, 4, 9, 4)
                    : new Padding(9, 4, 9, 4)
            };

            host.Controls.Add(control);
            host.Layout += (_, _) => LayoutCompactInputChild(host, control);
            control.Enter += (_, _) => host.ChildFocused = true;
            control.Leave += (_, _) => host.ChildFocused = false;
            LayoutCompactInputChild(host, control);
            return host;
        }

        private static void LayoutCompactInputChild(Control host, Control control)
        {
            var content = new Rectangle(
                host.Padding.Left,
                host.Padding.Top,
                Math.Max(1, host.ClientSize.Width - host.Padding.Horizontal),
                Math.Max(1, host.ClientSize.Height - host.Padding.Vertical));

            // Center fixed-height native editors within the content rectangle.
            if (control is TextBox or ComboBox)
            {
                int preferredHeight = Math.Min(content.Height, Math.Max(1, control.PreferredSize.Height));
                int top = content.Top + Math.Max(0, (content.Height - preferredHeight) / 2);
                control.SetBounds(content.Left, top, content.Width, preferredHeight);
            }
            else
            {
                control.SetBounds(content.Left, content.Top, content.Width, content.Height);
            }

        }

        private static void StyleSlider(ModernSlider slider)
        {
            slider.BackColor = Color.Transparent;
            slider.Height = 28;
            slider.Margin = new Padding(0);
            slider.SmallChange = 1;
            slider.LargeChange = 5;
            slider.AccentColor = Theme.AccentGreen;
        }

        private static TableLayoutPanel CreateSliderCluster(string label, ModernSlider slider, Label? valueLabel = null, int width = 150)
        {
            StyleSlider(slider);
            slider.Width = width;
            var panel = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = valueLabel == null ? 1 : 2,
                RowCount = 2,
                Margin = new Padding(0, 0, 14, 0)
            };
            panel.Controls.Add(CreateFieldLabel(label), 0, 0);
            if (valueLabel != null)
            {
                valueLabel.Font = Theme.SmallMonoFont;
                valueLabel.ForeColor = Theme.MutedText;
                valueLabel.Anchor = AnchorStyles.Right;
                panel.Controls.Add(valueLabel, 1, 0);
            }
            panel.Controls.Add(slider, 0, 1);
            if (valueLabel != null) panel.SetColumnSpan(slider, 2);
            return panel;
        }

        private static void StyleButton(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.ForeColor = b.ForeColor == SystemColors.ControlText ? Theme.Text : b.ForeColor;
            b.Font = Theme.ButtonFont;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.FlatAppearance.BorderSize = b is ModernButton ? 0 : 1;

            if (b is ModernButton modern)
            {
                modern.BorderColor = Theme.Border;
                if (!modern.Emphasized) modern.BackColor = Theme.RaisedBackground;
            }
            else
            {
                b.BackColor = Theme.RaisedBackground;
            }
        }

        private static int ButtonWidthFor(string text, int minimum = 90)
        {
            return Math.Max(minimum, TextRenderer.MeasureText(text, Theme.SmallMonoFont).Width + 28);
        }

        private static Label CreateCaption(string text)
        {
            var caption = CreateFieldLabel(text);
            caption.AutoSize = false;
            caption.Dock = DockStyle.Fill;
            caption.TextAlign = ContentAlignment.MiddleLeft;
            caption.Margin = new Padding(0, 0, 0, 3);
            return caption;
        }

        private static TableLayoutPanel CreateSectionHeader(string title, string subtitle)
        {
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var titleLabel = new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                AutoSize = false,
                ForeColor = Theme.Text,
                Font = Theme.SectionTitleFont,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0)
            };
            var subtitleLabel = new Label
            {
                Text = subtitle.ToUpperInvariant(),
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                ForeColor = Theme.HeaderText,
                Font = Theme.SmallMonoFont,
                Margin = new Padding(10, 0, 0, 0)
            };
            header.Controls.Add(titleLabel, 0, 0);
            header.Controls.Add(subtitleLabel, 1, 0);
            return header;
        }

        private static TableLayoutPanel CreateFixedField(string label, Control control, int width)
        {
            var panel = CreateFieldContainer(width);
            control.Margin = Padding.Empty;
            if (control is Button)
            {
                // Preserve compact button dimensions and align the HUD swatch
                // directly beneath its left-aligned caption.
                control.Dock = DockStyle.None;
                control.Anchor = AnchorStyles.Left;
            }
            else
            {
                control.Dock = DockStyle.Fill;
            }
            if (control is Label valueLabel)
            {
                valueLabel.AutoSize = false;
                valueLabel.TextAlign = ContentAlignment.MiddleLeft;
            }
            panel.Controls.Add(CreateCaption(label), 0, 0);
            panel.Controls.Add(control, 0, 1);
            return panel;
        }

        private static TableLayoutPanel CreateCompactField(string label, Control control, int width)
        {
            var panel = CreateFieldContainer(width);
            control.AccessibleName = label;
            panel.Controls.Add(CreateCaption(label), 0, 0);
            panel.Controls.Add(CreateCompactInputHost(control), 0, 1);
            return panel;
        }

        private static TableLayoutPanel CreateFillField(string label, Control control)
        {
            var panel = CreateFieldContainer(1);
            panel.Dock = DockStyle.Fill;
            control.AccessibleName = label;
            panel.Controls.Add(CreateCaption(label), 0, 0);
            panel.Controls.Add(CreateCompactInputHost(control), 0, 1);
            return panel;
        }

        private static TableLayoutPanel CreateFieldContainer(int width)
        {
            var panel = new TableLayoutPanel
            {
                Width = width,
                Height = 44,
                Dock = DockStyle.Fill,
                AutoSize = false,
                ColumnCount = 1,
                RowCount = 2,
                GrowStyle = TableLayoutPanelGrowStyle.FixedSize,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };

            // Use an explicit flexible column to prevent field-border clipping.
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, FieldCaptionHeight));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            return panel;
        }

        private static TableLayoutPanel CreateSliderCell(string label, ModernSlider slider, Label? valueLabel = null)
        {
            StyleSlider(slider);
            slider.Margin = new Padding(0);
            slider.Dock = DockStyle.Fill;
            slider.AccessibleName = label;

            valueLabel ??= new Label();
            valueLabel.Text = $"{slider.Value}%";
            slider.ValueChanged += (_, _) => valueLabel.Text = $"{slider.Value}%";

            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = Color.Transparent
            };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = Color.Transparent
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));

            header.Controls.Add(CreateCaption(label), 0, 0);
            valueLabel.AutoSize = false;
            valueLabel.Dock = DockStyle.Fill;
            valueLabel.Font = Theme.SmallMonoFont;
            valueLabel.ForeColor = Theme.MutedText;
            valueLabel.TextAlign = ContentAlignment.MiddleRight;
            valueLabel.Margin = new Padding(0);
            header.Controls.Add(valueLabel, 1, 0);

            var sliderHost = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(6, 3, 6, 0),
                BackColor = Color.Transparent
            };
            sliderHost.Controls.Add(slider);

            panel.Controls.Add(header, 0, 0);
            panel.Controls.Add(sliderHost, 0, 1);
            return panel;
        }

        private static TableLayoutPanel CreateServerRow(
            TextBox serverBox,
            NumericTextBox portBox,
            TextBox passwordBox,
            Button connectButton,
            Label serverUserCountLabel,
            Label statusLabel,
            Label versionLabel)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 12,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            connectButton.Width = 110;
            connectButton.Height = 32;
            connectButton.Margin = new Padding(0, FieldCaptionHeight, 0, 0);
            connectButton.Dock = DockStyle.Fill;

            serverUserCountLabel.AutoSize = false;
            serverUserCountLabel.Font = Theme.SmallMonoFont;
            serverUserCountLabel.TextAlign = ContentAlignment.MiddleLeft;
            serverUserCountLabel.AutoEllipsis = true;
            serverUserCountLabel.Margin = new Padding(0, FieldCaptionHeight, 0, 0);
            serverUserCountLabel.Dock = DockStyle.Fill;

            statusLabel.AutoSize = false;
            statusLabel.Font = Theme.SmallMonoFont;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.AutoEllipsis = true;
            statusLabel.Margin = new Padding(0, FieldCaptionHeight, 0, 0);
            statusLabel.Dock = DockStyle.Fill;

            versionLabel.AutoSize = false;
            versionLabel.Font = Theme.SmallMonoFont;
            versionLabel.TextAlign = ContentAlignment.MiddleRight;
            versionLabel.AutoEllipsis = true;
            versionLabel.Margin = new Padding(Gap, FieldCaptionHeight, 0, 0);
            versionLabel.Dock = DockStyle.Fill;

            row.Controls.Add(CreateCompactField("Server", serverBox, 140), 0, 0);
            row.Controls.Add(CreateCompactField("Port", portBox, 72), 2, 0);
            row.Controls.Add(CreateCompactField("Password", passwordBox, 96), 4, 0);
            row.Controls.Add(connectButton, 6, 0);
            row.Controls.Add(serverUserCountLabel, 8, 0);
            row.Controls.Add(statusLabel, 10, 0);
            row.Controls.Add(versionLabel, 11, 0);
            return row;
        }

        private static TableLayoutPanel CreateDeviceRow(
            TextBox callsignBox,
            DarkComboBox inputDeviceBox,
            Button testMicButton,
            DarkComboBox outputDeviceBox,
            DarkComboBox passthroughDeviceBox)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 9,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.334f));

            testMicButton.Height = 32;
            testMicButton.Dock = DockStyle.Fill;
            testMicButton.Margin = new Padding(0, FieldCaptionHeight, 0, 0);

            row.Controls.Add(CreateCompactField("Callsign", callsignBox, 140), 0, 0);
            row.Controls.Add(CreateFillField("Input", inputDeviceBox), 2, 0);
            row.Controls.Add(testMicButton, 4, 0);
            row.Controls.Add(CreateFillField("Output", outputDeviceBox), 6, 0);
            row.Controls.Add(CreateFillField("Passthrough", passthroughDeviceBox), 8, 0);
            return row;
        }

        private static TableLayoutPanel CreateApplicationAmbienceRow(DarkComboBox applicationBox)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            row.Controls.Add(CreateFillField("Application ambience", applicationBox), 0, 0);
            return row;
        }

        private static TableLayoutPanel CreateTopSliderTripleRow(
            ModernSlider firstSlider,
            ModernSlider secondSlider,
            ModernSlider thirdSlider,
            string firstLabel,
            string secondLabel,
            string thirdLabel)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap + 8));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap + 8));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.334f));
            row.Controls.Add(CreateSliderCell(firstLabel, firstSlider), 0, 0);
            row.Controls.Add(CreateSliderCell(secondLabel, secondSlider), 2, 0);
            row.Controls.Add(CreateSliderCell(thirdLabel, thirdSlider), 4, 0);
            return row;
        }

        // Two rows keep every label readable now that the toolbar carries nine buttons.
        private static TableLayoutPanel CreateToolbarRows(
            NumericTextBox pttReleaseDelayBox,
            Button icpBindingButton,
            Button bindingsButton,
            Button controlLockButton,
            Button hudLayoutButton,
            Button statusBarButton,
            Button subtitlesButton,
            Button recordButton,
            Button exportSettingsButton,
            Button importSettingsButton)
        {
            const int buttonHeight = 32;
            const int pttFieldWidth = 86;

            // The first row aligns its buttons with the PTT field's caption.
            foreach (var button in new[] { icpBindingButton, bindingsButton, controlLockButton })
            {
                button.Height = buttonHeight;
                button.Dock = DockStyle.Fill;
                button.Margin = new Padding(0, FieldCaptionHeight, 0, 0);
            }
            foreach (var button in new[]
                     {
                         hudLayoutButton, statusBarButton, subtitlesButton,
                         recordButton, exportSettingsButton, importSettingsButton
                     })
            {
                button.Height = buttonHeight;
                button.Dock = DockStyle.Fill;
                button.Margin = new Padding(0, Gap, 0, 0);
            }

            var firstRow = CreateToolbarRow(4);
            firstRow.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, pttFieldWidth);
            firstRow.Controls.Add(CreateCompactField("PTT ms", pttReleaseDelayBox, pttFieldWidth), 0, 0);
            firstRow.Controls.Add(icpBindingButton, 2, 0);
            firstRow.Controls.Add(bindingsButton, 4, 0);
            firstRow.Controls.Add(controlLockButton, 6, 0);

            // Six cells rather than a third row: at 760px content width that leaves
            // ~120px per button, which the short labels fit, and it keeps
            // MainFormLayoutPolicy.OperationsStripHeight at two rows.
            var secondRow = CreateToolbarRow(6);
            secondRow.Controls.Add(hudLayoutButton, 0, 0);
            secondRow.Controls.Add(statusBarButton, 2, 0);
            secondRow.Controls.Add(subtitlesButton, 4, 0);
            secondRow.Controls.Add(recordButton, 6, 0);
            secondRow.Controls.Add(exportSettingsButton, 8, 0);
            secondRow.Controls.Add(importSettingsButton, 10, 0);

            var rows = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, FieldCaptionHeight + buttonHeight));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rows.Controls.Add(firstRow, 0, 0);
            rows.Controls.Add(secondRow, 0, 1);
            return rows;
        }

        // Builds equal-width toolbar cells separated by fixed gap columns.
        private static TableLayoutPanel CreateToolbarRow(int cellCount)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = cellCount * 2 - 1,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (var cell = 0; cell < cellCount; cell++)
            {
                if (cell > 0) row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cellCount));
            }
            return row;
        }

        private static TableLayoutPanel CreateRadioHeaderRow(
            TextBox nameBox,
            Label userCountLabel,
            TextBox passcode,
            Label encryptState,
            Button colorButton,
            Label statusBadge)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 11,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, MainFormLayoutPolicy.RadioTitleColumnWidth));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));

            userCountLabel.Margin = new Padding(0);
            userCountLabel.TextAlign = ContentAlignment.MiddleLeft;

            passcode.Width = 100;
            passcode.Height = 22;
            encryptState.AutoSize = false;
            encryptState.Font = Theme.SmallMonoFont;
            encryptState.TextAlign = ContentAlignment.MiddleLeft;
            encryptState.Margin = new Padding(0, 0, 2, 0);

            colorButton.Width = 42;
            colorButton.Height = 24;
            colorButton.Margin = new Padding(0, 0, 2, 0);

            statusBadge.Dock = DockStyle.None;
            statusBadge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            statusBadge.Margin = Padding.Empty;
            statusBadge.Width = MainFormLayoutPolicy.RadioActivityBadgeColumnWidth;
            if (statusBadge is StatusBadge badge)
                badge.FlatRightEdge = true;

            row.Controls.Add(nameBox, 0, 0);
            row.Controls.Add(CreateFixedField("Users", userCountLabel, 76), 2, 0);
            row.Controls.Add(CreateCompactField("Key", passcode, 120), 4, 0);
            row.Controls.Add(CreateFixedField("", encryptState, 76), 6, 0);
            row.Controls.Add(CreateFixedField("HUD", colorButton, 50), 8, 0);
            row.Controls.Add(statusBadge, 10, 0);
            return row;
        }

        private static TableLayoutPanel CreateRadioSettingsRow(
            NumericTextBox freq,
            ModernSlider vol,
            Label volValue,
            DarkComboBox ear,
            Button powerButton)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 8,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            // Power sits beside the level it gates.
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
            // Separate the output selector from the activity rail.
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));

            row.Controls.Add(CreateCompactField("Frequency (MHz)", freq, 108), 0, 0);
            row.Controls.Add(CreateSliderCell("VOL", vol, volValue), 2, 0);
            row.Controls.Add(CreateFixedField("PWR", powerButton, 62), 4, 0);
            row.Controls.Add(CreateCompactField("Output", ear, 104), 6, 0);
            return row;
        }

        private static TableLayoutPanel CreateField(string label, Control control, int width = 0)
        {
            var panel = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 0, 14, 0)
            };
            control.Width = width > 0 ? width : control.Width;
            control.Height = Math.Max(control.Height, 28);
            panel.Controls.Add(CreateFieldLabel(label), 0, 0);
            panel.Controls.Add(control, 0, 1);
            return panel;
        }

        private static TableLayoutPanel CreateRow(params Control[] controls) => CreateRow(true, controls);

        // Keep every control on one row with a trailing flexible column.
        private static TableLayoutPanel CreateRow(bool autoStyleMargins, params Control[] controls)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = controls.Length + 1,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < controls.Length; i++)
            {
                var control = controls[i];
                if (autoStyleMargins)
                {
                    control.Margin = control switch
                    {
                        Label => new Padding(0, 5, 8, 0),
                        Button => new Padding(0, 0, 10, 0),
                        ModernSlider => new Padding(0, 0, 14, 0),
                        _ => control.Margin
                    };
                }
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.Controls.Add(control, i, 0);
            }
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return row;
        }

        internal static string CompactPttDisplayName(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName)) return "Unbound";
            if (displayName.StartsWith("Keyboard: ", StringComparison.OrdinalIgnoreCase))
                return displayName[10..];
            if (displayName.StartsWith("Joystick button ", StringComparison.OrdinalIgnoreCase))
                return "Joy Btn " + displayName[16..];
            return displayName;
        }

        private static TableLayoutPanel CreatePttRow(
            DarkComboBox channelBox,
            TextBox channelNameBox,
            Label pttPrimaryLabel,
            Button pttPrimaryButton,
            Label pttSecondaryLabel,
            Button pttSecondaryButton)
        {
            // Use the PTT captions as compact binding-capture buttons.
            const int pttRowHeight = 46;
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 9,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap + 8));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap + 8));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, pttRowHeight));

            pttPrimaryButton.Text = "PTT A";
            pttSecondaryButton.Text = "PTT B";
            foreach (var button in new[] { pttPrimaryButton, pttSecondaryButton })
            {
                button.Dock = DockStyle.Fill;
                button.Height = 30;
                button.Margin = new Padding(0, FieldCaptionHeight, 0, 0);
                button.TextAlign = ContentAlignment.MiddleCenter;
            }

            foreach (var label in new[] { pttPrimaryLabel, pttSecondaryLabel })
            {
                label.AutoSize = false;
                label.Height = pttRowHeight;
                label.Dock = DockStyle.Fill;
                label.TextAlign = ContentAlignment.MiddleLeft;
                label.AutoEllipsis = true;
                label.Margin = new Padding(8, FieldCaptionHeight, 6, 0);
            }

            row.Controls.Add(CreateCompactField("Channel", channelBox, 128), 0, 0);
            row.Controls.Add(new Panel { Dock = DockStyle.Fill }, 1, 0);
            row.Controls.Add(CreateCompactField("Channel Name", channelNameBox, 142), 2, 0);
            row.Controls.Add(new Panel { Dock = DockStyle.Fill }, 3, 0);
            row.Controls.Add(pttPrimaryButton, 4, 0);
            row.Controls.Add(pttPrimaryLabel, 5, 0);
            row.Controls.Add(new Panel { Dock = DockStyle.Fill }, 6, 0);
            row.Controls.Add(pttSecondaryButton, 7, 0);
            row.Controls.Add(pttSecondaryLabel, 8, 0);
            return row;
        }

        private static void PopulateChannelSelector(DarkComboBox channelBox, RadioChannel channel)
        {
            channelBox.Items.Clear();
            for (var channelNumber = 1; channelNumber <= RadioChannel.PresetCount; channelNumber++)
                channelBox.Items.Add(channel.GetChannelDisplayName(channelNumber));
            channelBox.SelectedIndex = -1;
            channelBox.SelectedIndex = channel.SelectedChannel - 1;
        }

        private static void RefreshChannelSelector(RadioRow row)
        {
            var wasApplyingPreset = row.ApplyingPreset;
            row.ApplyingPreset = true;
            try
            {
                PopulateChannelSelector(row.ChannelBox, row.Channel);
            }
            finally
            {
                row.ApplyingPreset = wasApplyingPreset;
            }
        }

        private static TableLayoutPanel CreateHudField(Button colorButton)
        {
            var panel = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 0, 14, 0)
            };
            colorButton.Margin = new Padding(0);
            panel.Controls.Add(CreateFieldLabel("HUD"), 0, 0);
            panel.Controls.Add(colorButton, 0, 1);
            return panel;
        }

        // UI construction.

        /// <summary>
        /// Reapplies page width after WinForms creates or resizes native handles.
        /// </summary>
        private void FinalizeFixedWidthLayout()
        {
            if (_layoutInProgress || IsDisposed || Disposing)
                return;

            _layoutInProgress = true;
            try
            {
                var children = new Control[_page.Controls.Count];
                _page.Controls.CopyTo(children, 0);
                _page.SuspendLayout();
                foreach (var child in children)
                    child.SuspendLayout();
                try
                {
                    var scaledContentWidth = MainFormLayoutPolicy.ScaleLogical(PreferredContentWidth, DeviceDpi);
                    _page.Width = scaledContentWidth;

                    // Most cards use explicit widths. Apply their final fixed
                    // geometry once after native handle and DPI creation.
                    foreach (var child in children)
                    {
                        if (child.Width != scaledContentWidth)
                            child.Width = scaledContentWidth;
                    }

                    _page.Visible = true;
                }
                finally
                {
                    foreach (var child in children)
                        child.ResumeLayout(performLayout: true);
                    _page.ResumeLayout(performLayout: true);
                }

                UpdateAutoScrollMinSize();
            }
            finally
            {
                _layoutInProgress = false;
            }
        }

        private void BuildUi()
        {
            _page.RowCount = 0;
            _page.RowStyles.Clear();
            _page.Controls.Clear();
            _radioRows.Clear();

            _page.Width = PreferredContentWidth;
            _page.Left = 0;
            _page.Top = 0;
            _page.BackColor = Theme.Background;
            _page.Margin = new Padding(0);
            _scrollHost.Content = _page;

            StyleField(_serverBox);
            StyleField(_portBox);
            StyleField(_serverPasswordBox);
            StyleButton(_connectButton);
            StyleField(_callsignBox);
            StyleField(_inputDeviceBox);
            StyleField(_outputDeviceBox);
            StyleField(_passthroughDeviceBox);
            StyleField(_applicationAmbienceBox);
            StyleButton(_testMicButton);
            _hudLayoutButton.Text = "Customize HUD";
            StyleButton(_hudLayoutButton);
            StyleButton(_statusBarButton);
            StyleButton(_subtitlesButton);
            StyleButton(_recordButton);
            StyleButton(_icpBindingButton);
            StyleButton(_bindingsButton);
            StyleButton(_controlLockButton);
            StyleButton(_exportSettingsButton);
            StyleButton(_importSettingsButton);
            StyleField(_pttReleaseDelayBox);

            foreach (var (index, name) in AudioDeviceEnumerator.GetInputDevices())
                _inputDeviceBox.Items.Add(new DeviceItem(index, name));
            var outputDevices = AudioDeviceEnumerator.GetOutputDevices();
            foreach (var (index, name) in outputDevices)
                _outputDeviceBox.Items.Add(new DeviceItem(index, name));
            _passthroughDeviceBox.Items.Add(new EndpointItem(null, "Disabled"));
            foreach (var (id, name) in AudioDeviceEnumerator.GetOutputEndpoints())
                _passthroughDeviceBox.Items.Add(new EndpointItem(id, name));
            RefreshApplicationAmbienceItems();

            // Connection, identity, devices, and audio levels.
            var topCard = new ModernCard
            {
                Width = _page.Width,
                Height = TopCardHeight,
                FillColor = Theme.CardBackground,
                BorderColor = Theme.Border,
                CornerRadius = 12,
                Padding = new Padding(CardPadding, 10, CardPadding, 10),
                ColumnCount = 1,
                RowCount = 6
            };
            topCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            topCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            topCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            topCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            topCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            topCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            topCard.Controls.Add(CreateSectionHeader("Settings", "server / identity / devices"), 0, 0);
            topCard.Controls.Add(CreateServerRow(_serverBox, _portBox, _serverPasswordBox, _connectButton, _serverUserCountLabel, _statusLabel, _versionLabel), 0, 1);
            topCard.Controls.Add(CreateDeviceRow(
                _callsignBox,
                _inputDeviceBox,
                _testMicButton,
                _outputDeviceBox,
                _passthroughDeviceBox), 0, 2);
            topCard.Controls.Add(CreateApplicationAmbienceRow(_applicationAmbienceBox), 0, 3);
            topCard.Controls.Add(CreateTopSliderTripleRow(
                _inputGainSlider,
                _applicationAmbienceGainSlider,
                _passthroughVolumeSlider,
                "Input gain",
                "Ambience volume",
                "Passthrough volume"), 0, 4);
            topCard.Controls.Add(CreateTopSliderTripleRow(
                _inputClickVolSlider,
                _outputClickVolSlider,
                _talkOverVolSlider,
                "TX click",
                "RX click",
                "Talkover"), 0, 5);
            AddPageRow(topCard, 10);

            // Global controls.
            var toolbar = new ModernCard
            {
                Width = _page.Width,
                Height = ToolbarCardHeight,
                FillColor = Theme.CardBackground,
                BorderColor = Theme.Border,
                CornerRadius = 12,
                Padding = new Padding(CardPadding, 8, CardPadding, 8),
                ColumnCount = 1,
                RowCount = 2
            };
            toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            toolbar.Controls.Add(CreateSectionHeader("Controls", "PTT / ICP / KEYS / HUD / profile"), 0, 0);
            toolbar.Controls.Add(CreateToolbarRows(
                _pttReleaseDelayBox,
                _icpBindingButton,
                _bindingsButton,
                _controlLockButton,
                _hudLayoutButton,
                _statusBarButton,
                _subtitlesButton,
                _recordButton,
                _exportSettingsButton,
                _importSettingsButton), 0, 1);
            AddPageRow(toolbar, 10);

            foreach (var ch in _channels)
            {
                var card = CreateRadioCard(ch, out var body, out var statusBadge, out var rail, out var userCountHeaderLabel);

                var nameBox = new TextBox
                {
                    Text = ch.DisplayName,
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.CardBackground,
                    ForeColor = Theme.Text,
                    Font = Theme.RadioTitleFont,
                    MaxLength = 24,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, 10, 0, 8),
                    AccessibleName = $"{ch.Name} name"
                };
                nameBox.SizeChanged += (_, _) => FitRadioNameFont(nameBox);
                nameBox.Disposed += (_, _) =>
                {
                    if (!ReferenceEquals(nameBox.Font, Theme.RadioTitleFont)) nameBox.Font.Dispose();
                };

                var freq = new NumericTextBox
                {
                    Width = 108,
                    DecimalPlaces = 3,
                    Increment = 0.025m,
                    Minimum = 2,
                    Maximum = 999,
                    Value = (decimal)Math.Clamp(ch.Frequency, 2f, 999f)
                };
                StyleField(freq);

                var channelBox = new DarkComboBox { Width = 128, DropDownWidth = 220 };
                StyleField(channelBox);
                PopulateChannelSelector(channelBox, ch);

                var channelNameBox = new TextBox
                {
                    Width = 142,
                    Text = ch.SelectedChannelName,
                    MaxLength = 24,
                    AccessibleName = $"{ch.Name} channel name"
                };
                StyleField(channelNameBox);

                var vol = new ModernSlider
                {
                    Minimum = 0,
                    Maximum = (int)(RadioChannel.MaxReceiveVolume * 100),
                    Value = Math.Clamp(
                        (int)Math.Round(ch.Volume * 100),
                        0,
                        (int)(RadioChannel.MaxReceiveVolume * 100))
                };
                var volValue = CreateLabel($"{vol.Value}%", muted: true);
                volValue.Font = Theme.SmallMonoFont;
                StyleSlider(vol);

                var ear = new DarkComboBox { Width = 96, DropDownWidth = 112 };
                StyleField(ear);
                ear.Items.AddRange(new object[] { RadioEar.Left, RadioEar.Both, RadioEar.Right });
                ear.SelectedItem = ch.Ear;

                var passcode = new TextBox { Width = 108, Text = ch.Passcode, UseSystemPasswordChar = true };
                StyleField(passcode);

                var encryptStateVisual = RadioEncryptionVisualState.ForPasscode(ch.Passcode);
                var encryptState = CreateLabel(encryptStateVisual.Text);
                encryptState.ForeColor = encryptStateVisual.ForeColor;
                encryptState.Font = Theme.SmallMonoFont;
                var userCountLabel = userCountHeaderLabel;

                var colorButton = new ModernButton
                {
                    Text = string.Empty,
                    Width = 44,
                    Height = 28,
                    Emphasized = true,
                    BackColor = ch.HudColor,
                    ForeColor = Theme.Text,
                    CornerRadius = 6,
                    Margin = Padding.Empty,
                    AccessibleName = $"{ch.Name} HUD color"
                };
                StyleButton(colorButton);
                colorButton.BackColor = ch.HudColor;

                var powerButton = new ModernButton
                {
                    Text = "ON",
                    Width = 56,
                    Height = 28,
                    CornerRadius = 6,
                    Margin = Padding.Empty,
                    AccessibleName = $"{ch.Name} power"
                };
                StyleButton(powerButton);

                body.Controls.Add(CreateRadioHeaderRow(nameBox, userCountHeaderLabel, passcode, encryptState, colorButton, statusBadge), 0, 0);
                FitRadioNameFont(nameBox);
                body.Controls.Add(CreateRadioSettingsRow(freq, vol, volValue, ear, powerButton), 0, 1);

                var pttPrimaryButton = new ModernButton { Text = "PTT A", Width = 74, Height = 30 };
                StyleButton(pttPrimaryButton);
                var pttPrimaryLabel = CreateLabel("Unbound", muted: true);
                pttPrimaryLabel.AutoSize = false;

                var pttSecondaryButton = new ModernButton { Text = "PTT B", Width = 74, Height = 30 };
                StyleButton(pttSecondaryButton);
                var pttSecondaryLabel = CreateLabel("Unbound", muted: true);
                pttSecondaryLabel.AutoSize = false;

                body.Controls.Add(CreatePttRow(channelBox, channelNameBox, pttPrimaryLabel, pttPrimaryButton, pttSecondaryLabel, pttSecondaryButton), 0, 2);

                _radioRows.Add(new RadioRow
                {
                    Channel = ch,
                    NameBox = nameBox,
                    ChannelBox = channelBox,
                    ChannelNameBox = channelNameBox,
                    Freq = freq,
                    Vol = vol,
                    Ear = ear,
                    Passcode = passcode,
                    PttPrimaryButton = pttPrimaryButton,
                    PttPrimaryLabel = pttPrimaryLabel,
                    PttSecondaryButton = pttSecondaryButton,
                    PttSecondaryLabel = pttSecondaryLabel,
                    ColorButton = colorButton,
                    PowerButton = powerButton,
                    UserCountLabel = userCountLabel,
                    Rail = rail,
                    StatusBadge = statusBadge,
                    VolumeValueLabel = volValue,
                    EncryptStateLabel = encryptState
                });
                UpdateRadioActivity(ch);
                AddPageRow(card, 10);
            }

            // Activity log.
            var logCard = new ModernCard
            {
                Width = _page.Width,
                Height = LogCardHeight,
                FillColor = Theme.CardBackground,
                BorderColor = Theme.Border,
                CornerRadius = 12,
                Padding = new Padding(CardPadding, 10, CardPadding, 12),
                ColumnCount = 1,
                RowCount = 2
            };
            logCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            logCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            logCard.Controls.Add(CreateSectionHeader("Activity log", "connection / radio events"), 0, 0);

            var logHost = new DarkInputHost
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 0),
                Padding = new Padding(1),
                ShowBorder = true,
                BackColor = Theme.CardBackground
            };
            _logBox.Dock = DockStyle.Fill;
            _logBox.Margin = Padding.Empty;
            _logBox.BorderStyle = BorderStyle.None;
            _logBox.BackColor = Theme.FieldBackground;
            _logBox.ForeColor = Theme.MutedText;
            _logBox.Font = Theme.MonoFont;
            logHost.Controls.Add(_logBox);
            logCard.Controls.Add(logHost, 0, 1);
            AddPageRow(logCard, MainFormLayoutPolicy.HorizontalMargin);

            _page.PerformLayout();
            UpdateAutoScrollMinSize();
        }

        private void UpdateAutoScrollMinSize()
        {
            _scrollHost.RefreshScrollMetrics();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ClientDiagnostics.Current?.LogLifecycle(ErrorCodes.ClientFormShown, "main form shown");
            FinalizeFixedWidthLayout();
            ReportCommandLineWarnings();
            // Started once the window exists, so early callers never race the handle.
            StartControlApi();
            if (!_updateCheckStarted)
            {
                _updateCheckStarted = true;
                _ = CheckForUpdatesAsync();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDpiWindowConstraints();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpiWindowConstraints();
            FinalizeFixedWidthLayout();
        }

        private void ApplyDpiWindowConstraints()
        {
            var scaledWidth = MainFormLayoutPolicy.ScaleLogical(PreferredWindowWidth, DeviceDpi);
            var scaledMinimumHeight = MainFormLayoutPolicy.ScaleLogical(MainFormLayoutPolicy.MinimumWindowHeight, DeviceDpi);
            MinimumSize = new Size(scaledWidth, scaledMinimumHeight);
            MaximumSize = new Size(scaledWidth, MainFormLayoutPolicy.MaximumWindowHeight);
            if (WindowState == FormWindowState.Normal && Width != scaledWidth)
                Width = scaledWidth;

            if (!_initialDpiSizeApplied)
            {
                _initialDpiSizeApplied = true;
                var preferredHeight = MainFormLayoutPolicy.ScaleLogical(PreferredWindowHeight, DeviceDpi);
                var workingHeight = Math.Max(scaledMinimumHeight, Screen.FromControl(this).WorkingArea.Height - 20);
                Height = Math.Min(preferredHeight, workingHeight);
            }
        }

        private async System.Threading.Tasks.Task CheckForUpdatesAsync()
        {
            try
            {
                var update = await GitHubUpdateChecker.CheckAsync(
                    ApplicationVersion.Current,
                    _updateCheckCancellation.Token);
                if (update == null || IsDisposed || Disposing) return;

                _availableUpdateUrl = update.ReleaseUrl;
                TitleBar.UpdateText = $"UPDATE {update.Version}";
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }

        private void OpenAvailableUpdate()
        {
            if (string.IsNullOrWhiteSpace(_availableUpdateUrl)) return;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _availableUpdateUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogSafe($"Unable to open update page: {ex.Message}");
            }
        }

        private void WireEvents()
        {
            TitleBar.UpdateRequested += (_, _) => OpenAvailableUpdate();

            foreach (var row in _radioRows)
            {
                var localRow = row;

                localRow.NameBox.TextChanged += (_, _) =>
                {
                    localRow.Channel.LocalName = localRow.NameBox.Text;
                    FitRadioNameFont(localRow.NameBox);
                    _overlay.Invalidate();
                    _icpOverlay.RefreshRadioNames();
                    _statusOverlay.RefreshContent();
                    PublishControlApiRadios();
                };

                localRow.Freq.ValueChanged += (_, _) =>
                {
                    if (localRow.ApplyingPreset) return;
                    localRow.Channel.SetActiveFrequency((float)localRow.Freq.Value);
                    ResubscribeIfConnected();
                    _audioEngine?.OnChannelTuningChanged(localRow.Channel);
                    _statusOverlay.RefreshContent();
                    PublishControlApiRadios();
                };
                localRow.ChannelBox.SelectedIndexChanged += (_, _) =>
                {
                    if (localRow.ApplyingPreset || localRow.ChannelBox.SelectedIndex < 0) return;
                    ApplyRadioChannelSelection(localRow, localRow.ChannelBox.SelectedIndex + 1);
                };
                localRow.ChannelNameBox.TextChanged += (_, _) =>
                {
                    if (localRow.ApplyingPreset) return;
                    localRow.Channel.SetActiveChannelName(localRow.ChannelNameBox.Text);
                    RefreshChannelSelector(localRow);
                    _icpOverlay.RefreshChannelNames();
                    PublishControlApiRadios();
                };
                localRow.Vol.ValueChanged += (_, _) => ApplyRadioVolume(localRow);
                localRow.Ear.SelectedIndexChanged += (_, _) =>
                {
                    if (localRow.Ear.SelectedItem is RadioEar ear)
                    {
                        localRow.Channel.Ear = ear;
                        _audioEngine?.UpdateChannelEar(localRow.Channel);
                        PublishControlApiRadios();
                    }
                };
                localRow.Passcode.TextChanged += (_, _) =>
                {
                    if (localRow.ApplyingPreset) return;
                    localRow.Channel.SetActivePasscode(localRow.Passcode.Text);
                    UpdateEncryptState(localRow);
                    ResubscribeIfConnected();
                    _audioEngine?.OnChannelTuningChanged(localRow.Channel);
                    PublishControlApiRadios();
                };

                localRow.PttPrimaryButton.Click += (_, _) =>
                    StartPttCapture(localRow.Channel, PttSlot.Primary, localRow.PttPrimaryButton, localRow.PttPrimaryLabel);
                localRow.PttSecondaryButton.Click += (_, _) =>
                    StartPttCapture(localRow.Channel, PttSlot.Secondary, localRow.PttSecondaryButton, localRow.PttSecondaryLabel);

                localRow.PowerButton.Click += (_, _) =>
                    SetRadioPower(localRow, !localRow.Channel.IsPoweredOn);

                localRow.ColorButton.Click += (_, _) =>
                {
                    ExitHudCustomizationMode();
                    using var dialog = new ColorDialog { Color = localRow.Channel.HudColor, FullOpen = true };
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        ApplyHudColor(localRow, dialog.Color);
                        SaveCurrentSettings();
                        PublishControlApiRadios();
                    }
                };
            }

            _connectButton.Click += (_, _) => ToggleConnection();
            _callsignBox.TextChanged += (_, _) =>
            {
                if (_audioEngine != null) _audioEngine.Callsign = _callsignBox.Text;
                if (_relayClient != null) _relayClient.Callsign = _callsignBox.Text;
                ResubscribeIfConnected();
            };
            _pttReleaseDelayBox.ValueChanged += (_, _) => _pttReleaseDelayMs = (int)_pttReleaseDelayBox.Value;

            _inputDeviceBox.SelectedIndexChanged += (_, _) =>
            {
                SetMicTestActive(false);
                if (_inputDeviceBox.SelectedItem is DeviceItem item) _audioEngine?.SetInputDevice(item.Index);
            };
            _outputDeviceBox.SelectedIndexChanged += (_, _) =>
            {
                SetMicTestActive(false);
                if (_outputDeviceBox.SelectedItem is DeviceItem item) _audioEngine?.SetOutputDevice(item.Index);
            };
            _testMicButton.Click += (_, _) => SetMicTestActive(_audioEngine?.IsMicTestActive != true);
            _passthroughDeviceBox.SelectedIndexChanged += (_, _) => ApplySelectedPassthroughDevice();
            _applicationAmbienceBox.DropDownOpening += (_, _) => RefreshApplicationAmbienceItems();
            _applicationAmbienceBox.SelectedIndexChanged += (_, _) =>
            {
                if (!_refreshingApplicationAmbience) ApplySelectedApplicationAmbience();
            };
            _applicationAmbienceGainSlider.ValueChanged += (_, _) =>
            {
                if (_audioEngine != null)
                    _audioEngine.ApplicationAmbienceGain = _applicationAmbienceGainSlider.Value / 100f;
            };
            _passthroughVolumeSlider.ValueChanged += (_, _) =>
            {
                if (_audioEngine != null)
                    _audioEngine.PassthroughVolume = _passthroughVolumeSlider.Value / 100f;
            };
            _inputGainSlider.ValueChanged += (_, _) =>
            {
                if (_audioEngine != null) _audioEngine.InputGain = _inputGainSlider.Value / 100f;
            };
            _inputClickVolSlider.ValueChanged += (_, _) =>
            {
                if (_audioEngine != null) _audioEngine.InputClickVolume = _inputClickVolSlider.Value / 100f;
            };
            _talkOverVolSlider.ValueChanged += (_, _) =>
            {
                if (_audioEngine != null) _audioEngine.TalkOverWarningVolume = _talkOverVolSlider.Value / 100f;
            };
            _outputClickVolSlider.ValueChanged += (_, _) =>
            {
                if (_audioEngine != null) _audioEngine.OutputClickVolume = _outputClickVolSlider.Value / 100f;
            };

            _controlLockButton.Click += (_, _) =>
            {
                _controlLockEnabled = !_controlLockEnabled;
                ApplyControlLock();
                SaveCurrentSettings();
            };
            _icpBindingButton.Click += (_, _) => StartIcpToggleCapture();
            _bindingsButton.Click += (_, _) => OpenKeybindingsWindow();

            _hudLayoutButton.Click += (_, _) =>
            {
                if (_hudEditMode)
                {
                    ExitHudCustomizationMode();
                }
                else
                {
                    _hudEditMode = true;
                    _overlay.SetEditMode(true);
                    _icpOverlay.SetEditMode(true);
                    _statusOverlay.SetEditMode(true);
                    _transcriptOverlay.SetEditMode(true);
                    _hudLayoutButton.Text = "Done HUD";
                }
            };
            _statusBarButton.Click += (_, _) =>
            {
                SetStatusBarEnabled(!_statusOverlay.OverlayEnabled);
                SaveCurrentSettings();
            };
            _subtitlesButton.Click += (_, _) => ToggleSubtitles();
            _recordButton.Click += (_, _) => ToggleCommsRecording();
            _overlay.LayoutChanged += SaveCurrentSettings;
            _icpOverlay.LayoutChanged += SaveCurrentSettings;
            _statusOverlay.LayoutChanged += SaveCurrentSettings;
            _transcriptOverlay.LayoutChanged += SaveCurrentSettings;
            _icpOverlay.EscapeRequested += ExitHudCustomizationMode;
            _icpOverlay.ChangeConfirmed += (channel, selectedChannel, volume) =>
            {
                var row = _radioRows.Find(candidate => ReferenceEquals(candidate.Channel, channel));
                if (row == null) return;
                if (selectedChannel.HasValue)
                    ApplyRadioChannelSelection(row, selectedChannel.Value);
                row.Vol.Value = Math.Clamp(volume, row.Vol.Minimum, row.Vol.Maximum);
                SaveCurrentSettings();
            };

            _exportSettingsButton.Click += (_, _) => ExportSettings();
            _importSettingsButton.Click += (_, _) => ImportSettings();

            _pttInput.Start();
            _pttInput.PttDown += OnPttDown;
            _pttInput.PttUp += OnPttUp;
            _pttInput.IcpTogglePressed += () => PostToUi(_icpOverlay.ToggleOverlay);
            _pttInput.EscapePressed += () => PostToUi(HandleGlobalEscape);
            _pttInput.ActionTriggered += actionId => PostToUi(() => HandleHotkeyAction(actionId));
            _pttInput.AxisActionChanged += (actionId, value) => PostToUi(() => HandleAxisAction(actionId, value));

            _audioEngine = new AudioEngine(_channels, clientId: _identity) { Callsign = _callsignBox.Text };
            _audioEngine.AudioCaptured += (_, e) => _relayClient?.SendAudio(e.Packet);
            _audioEngine.ApplicationAmbienceCaptureFailed += (_, e) =>
                LogSafe($"Application ambience capture failed: {e.Message}");
            _audioEngine.TransmissionStarted += (_, e) => OnTransmissionStarted(e);
            _audioEngine.TransmissionEnded += (_, e) => OnTransmissionEnded(e);

            // Create overlay handles before background callbacks begin.
            _ = _overlay.Handle;
            _ = _icpOverlay.Handle;
            _ = _statusOverlay.Handle;
            _ = _transcriptOverlay.Handle;
        }

        private void ExitHudCustomizationMode()
        {
            if (!_hudEditMode) return;
            _hudEditMode = false;
            _overlay.SetEditMode(false);
            _icpOverlay.SetEditMode(false);
            _statusOverlay.SetEditMode(false);
            _transcriptOverlay.SetEditMode(false);
            _hudLayoutButton.Text = "Customize HUD";
            SaveCurrentSettings();
        }

        /// <summary>
        /// Shows or hides the always-visible radio status bar and reflects the
        /// state on its toolbar button.
        /// </summary>
        private void SetStatusBarEnabled(bool enabled)
        {
            _statusOverlay.SetOverlayEnabled(enabled);
            _statusBarButton.Text = enabled ? "Hide Status Bar" : "Show Status Bar";
            _statusBarButton.BackColor = enabled ? Theme.TealDim : Theme.FieldBackground;
            _statusBarButton.ForeColor = Theme.Text;
            _statusBarButton.Invalidate();
        }

        /// <summary>
        /// Switches local speech-to-text on or off. Enabling loads the model on a
        /// background thread, because even a verified model takes a moment to read and
        /// the UI must not freeze while it does.
        /// </summary>
        private void ToggleSubtitles() =>
            SetSubtitlesEnabled(_transcription == null, allowSetupPrompt: true);

        /// <summary>
        /// Switches subtitles to an explicit state, so an on/off pair of bindings can be
        /// pressed repeatedly without flipping the feature back the other way.
        /// </summary>
        /// <param name="allowSetupPrompt">
        /// True from the toolbar button, where opening the model download window is
        /// expected. False from a hotkey: a modal dialog appearing over a game because
        /// someone knocked a HOTAS switch would be worse than doing nothing.
        /// </param>
        private void SetSubtitlesEnabled(bool enabled, bool allowSetupPrompt)
        {
            if (_subtitlesStarting) return;
            if (enabled == (_transcription != null)) return;

            if (!enabled)
            {
                StopSubtitles();
                _settings.Transcription.Enabled = false;
                SaveCurrentSettings();
                return;
            }

            var options = _settings.Transcription;
            var validation = options.Validate();
            if (!validation.IsValid)
            {
                LogSafe($"Subtitles: {validation.Error}");
                return;
            }

            if (!_modelStore.IsInstalled(validation.Tier))
            {
                // No model yet: explain the download rather than failing silently.
                if (allowSetupPrompt) OpenTranscriptionSetup();
                else LogSafe("Subtitles need a speech model. Press Subtitles to download one.");
                return;
            }

            StartSubtitles(validation, options);
        }

        private void StartSubtitles(TranscriptionValidation validation, TranscriptionOptions options)
        {
            _subtitlesStarting = true;
            _subtitlesButton.Enabled = false;
            _subtitlesButton.Text = "Loading…";
            _subtitlesButton.Invalidate();

            var modelPath = _modelStore.ModelPath(validation.Tier);
            var nativeDirectory = _modelStore.NativeDirectory;
            var language = options.Language;
            var snapshot = options.Clone();

            Task.Run(() =>
            {
                try
                {
                    var recognizer = WhisperSpeechRecognizer.Load(
                        modelPath, nativeDirectory, validation, language);
                    return (Service: new TranscriptionService(recognizer, snapshot), Error: (string?)null);
                }
                catch (Exception ex)
                {
                    ClientDiagnostics.Current?.LogException(
                        ErrorCodes.ClientTranscriptionFailure, "speech engine failed to load", ex);
                    return (Service: (TranscriptionService?)null, Error: ex.Message);
                }
            }).ContinueWith(task => PostToUi(() =>
            {
                _subtitlesStarting = false;
                _subtitlesButton.Enabled = true;

                var (service, error) = task.Result;
                if (service == null)
                {
                    // The audio path is untouched, so a failure here costs only the feature.
                    LogSafe($"Subtitles could not start: {error}");
                    ApplySubtitleButtonState(false);
                    return;
                }

                // The window can close, or teardown can start, while the model loads.
                if (IsDisposed || _audioEngine == null)
                {
                    service.Dispose();
                    ApplySubtitleButtonState(false);
                    return;
                }

                _transcription = service;
                _transcription.TranscriptReady += OnTranscriptReady;
                _audioEngine.VoiceTap = _transcription;
                _transcriptOverlay.SetLineLimits(validation.MaxLines, validation.HoldSeconds);
                _transcriptOverlay.SetOverlayEnabled(true);

                ApplySubtitleButtonState(true);
                _settings.Transcription.Enabled = true;
                SaveCurrentSettings();
                LogSafe($"Subtitles on ({validation.Tier.DisplayName}, {validation.Threads} threads).");
            }));
        }

        private void StopSubtitles()
        {
            // Detach first so no further audio enters the pipeline.
            if (_audioEngine != null) _audioEngine.VoiceTap = null;

            StopCommsRecording(announce: true);

            if (_transcription is { } service)
            {
                service.TranscriptReady -= OnTranscriptReady;
                service.Dispose();
                _transcription = null;
            }

            _transcriptOverlay.SetOverlayEnabled(false);
            _transcriptOverlay.Clear();
            ApplySubtitleButtonState(false);
        }

        private void ApplySubtitleButtonState(bool enabled)
        {
            _subtitlesButton.Text = enabled ? "Subtitles On" : "Subtitles Off";
            _subtitlesButton.BackColor = enabled ? Theme.TealDim : Theme.FieldBackground;
            _subtitlesButton.ForeColor = Theme.Text;
            _subtitlesButton.Invalidate();

            // Recording has nothing to write without transcripts.
            _recordButton.Enabled = enabled;
            if (!enabled) ApplyRecordButtonState(false);

            PublishControlApiTranscription();
        }

        /// <summary>
        /// Fans one transcript out to the overlay and, when running, the comms log.
        /// Called on the transcription worker; both consumers marshal for themselves.
        /// </summary>
        private void OnTranscriptReady(TranscriptLine line)
        {
            _transcriptOverlay.AddLine(line);
            _commsRecorder?.Write(line);
        }

        private void OpenTranscriptionSetup()
        {
            using var setup = new TranscriptionSetupForm(_modelStore, _settings.Transcription);
            setup.ShowDialog(this);

            if (setup.InstalledTierId is not { } tierId) return;

            _settings.Transcription.Model = tierId;
            SaveCurrentSettings();

            // The model is ready now, so carry on with what the user actually clicked.
            var validation = _settings.Transcription.Validate();
            if (validation.IsValid && _modelStore.IsInstalled(validation.Tier))
                StartSubtitles(validation, _settings.Transcription);
        }

        /// <summary>
        /// Starts or stops the comms log. Recording is never persisted as on: it is a
        /// deliberate per-session act, and resuming it silently would create surprise files.
        /// </summary>
        private void ToggleCommsRecording()
        {
            if (_transcription == null)
            {
                LogSafe("Turn subtitles on before recording comms.");
                return;
            }

            if (_commsRecorder != null)
            {
                StopCommsRecording(announce: true);
                return;
            }

            var directory = string.IsNullOrWhiteSpace(_settings.Transcription.TranscriptsDirectory)
                ? _modelStore.TranscriptsDirectory
                : _settings.Transcription.TranscriptsDirectory;

            var recorder = new CommsRecorder();
            if (!recorder.Start(
                    directory,
                    _callsignBox.Text,
                    ApplicationVersion.Current,
                    _channels,
                    out var error))
            {
                recorder.Dispose();
                LogSafe($"Comms log could not be started: {error}");
                return;
            }

            _commsRecorder = recorder;
            ApplyRecordButtonState(true);
            LogSafe($"Recording comms to {recorder.FilePath}");
        }

        private void StopCommsRecording(bool announce)
        {
            if (_commsRecorder is not { } recorder) return;

            _commsRecorder = null;
            var path = recorder.Stop();
            var count = recorder.TransmissionCount;
            recorder.Dispose();

            ApplyRecordButtonState(false);
            if (announce && path != null)
                LogSafe($"Comms log saved ({count} transmissions): {path}");
        }

        private void ApplyRecordButtonState(bool recording)
        {
            _recordButton.Text = recording ? "Recording" : "Record Off";
            _recordButton.BackColor = recording ? Theme.AmberDim : Theme.FieldBackground;
            _recordButton.ForeColor = Theme.Text;
            _recordButton.Invalidate();
            PublishControlApiTranscription();
        }

        /// <summary>
        /// Brings subtitles back if they were on last time. Never loads the model
        /// synchronously here: this runs during startup, and a missing model must leave
        /// the app behaving exactly as it did before the feature existed.
        /// </summary>
        private void RestoreSubtitlesIfEnabled()
        {
            var options = _settings.Transcription;
            if (options is not { Enabled: true }) return;

            var validation = options.Validate();
            if (!validation.IsValid || !_modelStore.IsInstalled(validation.Tier))
            {
                // Do not nag on every launch; the button still offers the download.
                options.Enabled = false;
                ApplySubtitleButtonState(false);
                return;
            }

            StartSubtitles(validation, options);
        }

        private void OnTransmissionStarted(TransmissionEventArgs e)
        {
            if (InvokeRequired) { PostToUi(() => OnTransmissionStarted(e)); return; }
            if (!e.IsLocalTransmit && !e.Channel.IsPoweredOn) return;
            if (e.Channel.IsPoweredOn)
                _overlay.ShowTransmission(e.Channel, e.IsLocalTransmit, e.RemoteCallsign, _callsignBox.Text, e.RemoteClientId, e.LifecycleSequence);
            if (e.IsLocalTransmit) _activityTracker.LocalStarted(e.Channel, e.LifecycleSequence);
            else _activityTracker.RemoteStarted(e.Channel, e.RemoteClientId, e.LifecycleSequence);
            UpdateRadioActivity(e.Channel);
        }

        private void OnTransmissionEnded(TransmissionEventArgs e)
        {
            if (InvokeRequired) { PostToUi(() => OnTransmissionEnded(e)); return; }
            _overlay.HideTransmission(e.Channel, e.IsLocalTransmit, e.RemoteClientId, e.LifecycleSequence);
            if (e.IsLocalTransmit) _activityTracker.LocalEnded(e.Channel, e.LifecycleSequence);
            else _activityTracker.RemoteEnded(e.Channel, e.RemoteClientId, e.LifecycleSequence);
            UpdateRadioActivity(e.Channel);
        }

        private void UpdateRadioActivity(RadioChannel channel)
        {
            var row = _radioRows.Find(r => ReferenceEquals(r.Channel, channel));
            if (row == null) return;
            if (!channel.IsPoweredOn)
            {
                row.StatusBadge.Text = "OFF";
                row.StatusBadge.ForeColor = Color.White;
                row.StatusBadge.BackColor = Theme.AccentRed;
                row.Rail.BackColor = Theme.AccentRed;
                row.StatusBadge.Invalidate();
                PublishControlApiActivity(channel);
                return;
            }

            var activity = _activityTracker.GetActivity(channel);
            if (activity == RadioActivityKind.Transmitting)
            {
                row.StatusBadge.Text = "TX";
                row.StatusBadge.ForeColor = Theme.AccentOrange;
                row.StatusBadge.BackColor = Theme.AccentOrange;
                row.Rail.BackColor = Theme.AccentOrange;
            }
            else if (activity == RadioActivityKind.Receiving)
            {
                row.StatusBadge.Text = "RX";
                row.StatusBadge.ForeColor = Theme.AccentGreen;
                row.StatusBadge.BackColor = Theme.AccentGreen;
                row.Rail.BackColor = Theme.AccentGreen;
            }
            else
            {
                row.StatusBadge.Text = "IDLE";
                row.StatusBadge.ForeColor = Theme.FaintText;
                row.StatusBadge.BackColor = Theme.SoftBorder;
                row.Rail.BackColor = Theme.SoftBorder;
            }
            row.StatusBadge.Invalidate();
            PublishControlApiActivity(channel);
        }

        /// <summary>
        /// Pushes a row's level through its power switch. The slider keeps the level
        /// even while the radio is off, so switching back on restores it.
        /// </summary>
        /// <summary>
        /// Pushes a row's level through its power switch. Turning the level to zero only
        /// silences the radio; the power switch alone decides whether it is off.
        /// </summary>
        private void ApplyRadioVolume(RadioRow row)
        {
            row.Channel.Volume = RadioPowerState.EffectiveVolume(
                row.Channel.IsPoweredOn,
                row.Vol.Value / 100f);
            row.VolumeValueLabel.Text = $"{row.Vol.Value}%";
            _audioEngine?.UpdateChannelVolume(row.Channel);
            PublishControlApiRadios();
        }

        private void SetRadioPower(RadioRow row, bool poweredOn)
        {
            if (row.Channel.IsPoweredOn == poweredOn) return;

            row.Channel.IsPoweredOn = poweredOn;
            ApplyRadioPowerState(row);
            LogSafe($"{row.Channel.DisplayName} switched {(poweredOn ? "on" : "off")}.");
            SaveCurrentSettings();
        }

        /// <summary>
        /// Applies everything that follows a radio's power switch: audible level,
        /// pending activity, presence membership, and the card's own indicators.
        /// </summary>
        private void ApplyRadioPowerState(RadioRow row)
        {
            ApplyRadioVolume(row);

            if (!row.Channel.IsPoweredOn)
            {
                CancelPttReleaseTimer(row.Channel);
                _activityTracker.RemoteEnded(row.Channel, "");
                _overlay.SuppressChannel(row.Channel);
            }

            ResubscribeIfConnected();
            UpdatePowerButton(row);
            UpdateRadioActivity(row.Channel);
            _statusOverlay.RefreshContent();
            PublishControlApiRadios();
        }

        private static void UpdatePowerButton(RadioRow row)
        {
            var state = RadioPowerState.For(row.Channel.IsPoweredOn);
            row.PowerButton.Text = state.ToggleButtonText;
            row.PowerButton.BackColor = state.IsOn ? Theme.TealDim : Theme.AccentRed;
            row.PowerButton.ForeColor = state.IsOn ? Theme.Text : Color.Black;
            row.PowerButton.Invalidate();
        }

        private static void UpdateEncryptState(RadioRow row)
        {
            var state = RadioEncryptionVisualState.ForPasscode(row.Passcode.Text);
            row.EncryptStateLabel.Text = state.Text;
            row.EncryptStateLabel.ForeColor = state.ForeColor;
        }

        private void ApplySavedGlobalSettings()
        {
            _serverBox.Text = _settings.ServerIp;
            _serverPasswordBox.Text = _settings.ServerPassword;
            if (_settings.Port >= (int)_portBox.Minimum && _settings.Port <= (int)_portBox.Maximum)
                _portBox.Value = _settings.Port;
            _callsignBox.Text = _settings.Callsign;
            if (_audioEngine != null) _audioEngine.Callsign = _settings.Callsign;
            _controlLockEnabled = _settings.ControlLockEnabled;
            _icpOverlay.SetSavedPosition(_settings.IcpX, _settings.IcpY);
            _statusOverlay.SetSavedPosition(_settings.StatusBarX, _settings.StatusBarY);
            SetStatusBarEnabled(_settings.StatusBarEnabled);
            _transcriptOverlay.SetSavedPosition(_settings.SubtitleX, _settings.SubtitleY);
            RestoreSubtitlesIfEnabled();
            ApplyControlLock();

            if (_settings.PttReleaseDelayMs >= (int)_pttReleaseDelayBox.Minimum &&
                _settings.PttReleaseDelayMs <= (int)_pttReleaseDelayBox.Maximum)
            {
                _pttReleaseDelayBox.Value = _settings.PttReleaseDelayMs;
            }
            _pttReleaseDelayMs = (int)_pttReleaseDelayBox.Value;

            SelectDeviceItem(_inputDeviceBox, _settings.InputDeviceIndex);
            SelectDeviceItem(_outputDeviceBox, _settings.OutputDeviceIndex);
            SelectEndpointItem(_passthroughDeviceBox, _settings.PassthroughDeviceId);
            _audioEngine?.SetInputDevice(_settings.InputDeviceIndex);
            _audioEngine?.SetOutputDevice(_settings.OutputDeviceIndex);
            ApplySelectedPassthroughDevice();
            RefreshApplicationAmbienceItems();
            ApplySelectedApplicationAmbience();

            _applicationAmbienceGainSlider.Value = Math.Clamp(
                (int)Math.Round(_settings.ApplicationAmbienceGain * 100),
                _applicationAmbienceGainSlider.Minimum,
                _applicationAmbienceGainSlider.Maximum);
            _passthroughVolumeSlider.Value = Math.Clamp(
                (int)Math.Round(_settings.PassthroughVolume * 100),
                _passthroughVolumeSlider.Minimum,
                _passthroughVolumeSlider.Maximum);
            _inputGainSlider.Value = Math.Clamp((int)Math.Round(_settings.InputGain * 100), _inputGainSlider.Minimum, _inputGainSlider.Maximum);
            _inputClickVolSlider.Value = Math.Clamp(
                (int)Math.Round(_settings.InputClickVolume * 100),
                _inputClickVolSlider.Minimum,
                _inputClickVolSlider.Maximum);
            _talkOverVolSlider.Value = Math.Clamp(
                (int)Math.Round(_settings.TalkOverWarningVolume * 100),
                _talkOverVolSlider.Minimum,
                _talkOverVolSlider.Maximum);
            _outputClickVolSlider.Value = Math.Clamp(
                (int)Math.Round(_settings.OutputClickVolume * 100),
                _outputClickVolSlider.Minimum,
                _outputClickVolSlider.Maximum);
            if (_audioEngine != null)
            {
                _audioEngine.ApplicationAmbienceGain = _applicationAmbienceGainSlider.Value / 100f;
                _audioEngine.PassthroughVolume = _passthroughVolumeSlider.Value / 100f;
                _audioEngine.InputGain = _inputGainSlider.Value / 100f;
                _audioEngine.InputClickVolume = _inputClickVolSlider.Value / 100f;
                _audioEngine.TalkOverWarningVolume = _talkOverVolSlider.Value / 100f;
                _audioEngine.OutputClickVolume = _outputClickVolSlider.Value / 100f;
            }
        }

        private void ApplyControlLock()
        {
            var state = RadioControlLock.For(_controlLockEnabled);
            _controlLockButton.Text = state.ToggleButtonText;
            _controlLockButton.BackColor = state.IsLocked ? Theme.AccentOrange : Theme.FieldBackground;
            _controlLockButton.ForeColor = state.IsLocked ? Color.Black : Theme.Text;
            _icpBindingButton.Enabled = state.CanChangePttBinding;
            _bindingsButton.Enabled = state.CanChangePttBinding;

            foreach (var row in _radioRows)
            {
                row.NameBox.Enabled = state.CanEditName;
                row.ChannelBox.Enabled = state.CanEditFrequency;
                row.ChannelNameBox.Enabled = state.CanEditName;
                row.Freq.Enabled = state.CanEditFrequency;
                row.Passcode.Enabled = state.CanEditPasscode;
                row.PttPrimaryButton.Enabled = state.CanChangePttBinding;
                row.PttSecondaryButton.Enabled = state.CanChangePttBinding;
            }
        }

        private static void SelectDeviceItem(DarkComboBox box, int deviceIndex)
        {
            foreach (var obj in box.Items)
            {
                if (obj is DeviceItem item && item.Index == deviceIndex) { box.SelectedItem = item; return; }
            }
            if (box.Items.Count > 0) box.SelectedIndex = 0;
        }

        private static void SelectEndpointItem(DarkComboBox box, string? endpointId)
        {
            foreach (var obj in box.Items)
            {
                if (obj is EndpointItem item &&
                    string.Equals(item.Id, endpointId, StringComparison.Ordinal))
                {
                    box.SelectedItem = item;
                    return;
                }
            }
            if (box.Items.Count > 0) box.SelectedIndex = 0;
        }

        private void RefreshApplicationAmbienceItems()
        {
            var selectedTarget = (_applicationAmbienceBox.SelectedItem as ApplicationItem)?.Target;
            string? desiredPath = selectedTarget?.ExecutablePath ?? _settings.ApplicationAmbienceExecutablePath;
            string desiredProcessName = selectedTarget?.ProcessName ?? _settings.ApplicationAmbienceProcessName;

            _refreshingApplicationAmbience = true;
            try
            {
                _applicationAmbienceBox.Items.Clear();
                var disabled = new ApplicationItem(null, "Disabled");
                _applicationAmbienceBox.Items.Add(disabled);

                if (!ApplicationAudioEnumerator.IsProcessLoopbackSupported)
                {
                    _applicationAmbienceBox.Enabled = false;
                    _applicationAmbienceBox.Items.Add(new ApplicationItem(
                        null,
                        "Unavailable on this Windows version"));
                    _applicationAmbienceBox.SelectedItem = disabled;
                    return;
                }

                _applicationAmbienceBox.Enabled = true;
                ApplicationItem? desiredItem = null;
                foreach (var target in ApplicationAudioEnumerator.GetRunningApplications())
                {
                    var item = new ApplicationItem(target, target.DisplayName);
                    _applicationAmbienceBox.Items.Add(item);
                    if (ApplicationAudioEnumerator.Matches(target, desiredPath, desiredProcessName))
                        desiredItem ??= item;
                }

                if (desiredItem == null && !string.IsNullOrWhiteSpace(desiredProcessName))
                {
                    string waitingName = $"Waiting for {desiredProcessName}";
                    var waitingTarget = new ApplicationAudioTarget(
                        0,
                        desiredProcessName,
                        desiredPath,
                        waitingName);
                    desiredItem = new ApplicationItem(waitingTarget, waitingName);
                    _applicationAmbienceBox.Items.Add(desiredItem);
                }

                _applicationAmbienceBox.SelectedItem = desiredItem ?? disabled;
            }
            finally
            {
                _refreshingApplicationAmbience = false;
            }
        }

        private void ApplySelectedApplicationAmbience()
        {
            var target = (_applicationAmbienceBox.SelectedItem as ApplicationItem)?.Target;
            _settings.ApplicationAmbienceExecutablePath = target?.ExecutablePath;
            _settings.ApplicationAmbienceProcessName = target?.ProcessName ?? "";
            _audioEngine?.SetApplicationAmbienceTarget(target);
        }

        private void ApplySelectedPassthroughDevice()
        {
            string? deviceId = _passthroughDeviceBox.SelectedItem is EndpointItem item
                ? item.Id
                : null;

            try
            {
                _audioEngine?.SetPassthroughDevice(deviceId);
            }
            catch (Exception ex)
            {
                LogSafe($"Passthrough device failed: {ex.Message}");
                SelectEndpointItem(_passthroughDeviceBox, null);
                _audioEngine?.SetPassthroughDevice(null);
            }
        }

        private void ApplySavedPttBindings()
        {
            _pttInput.SetIcpToggleBinding(FromSlotSettings(_settings.IcpToggle));
            UpdateIcpBindingButton(_pttInput.GetIcpToggleBinding());
            foreach (var row in _radioRows)
            {
                SetPttLabelUnbound(row.PttPrimaryLabel);
                SetPttLabelUnbound(row.PttSecondaryLabel);
                _pttInput.SetBinding(row.Channel, PttSlot.Primary, null);
                _pttInput.SetBinding(row.Channel, PttSlot.Secondary, null);

                var saved = _settings.Radios.Find(r => r.Name == row.Channel.Name)
                    ?? (row.Channel.Name == "RADIO 3" ? _settings.Radios.Find(r => r.Name == "INTERCOM") : null);
                if (saved == null) continue;

                ApplySavedSlot(saved.PttPrimary, row.Channel, PttSlot.Primary, row.PttPrimaryLabel);
                ApplySavedSlot(saved.PttSecondary, row.Channel, PttSlot.Secondary, row.PttSecondaryLabel);
            }
        }

        private void ApplySavedActionBindings()
        {
            foreach (var saved in _settings.ActionBindings ?? new List<ActionBindingSettings>())
            {
                // Drop ids that no longer exist, or that belong to PTT and axis slots,
                // so stale entries cannot fire from the wrong table.
                if (string.IsNullOrEmpty(saved.Action) ||
                    !_hotkeyActions.TryGetValue(saved.Action, out var action) ||
                    !action.IsHotkey)
                {
                    continue;
                }
                _pttInput.SetActionBinding(saved.Action, FromSlotSettings(saved.Binding));
            }

            foreach (var saved in _settings.AxisBindings ?? new List<AxisBindingSettings>())
            {
                if (string.IsNullOrEmpty(saved.Action) ||
                    !_hotkeyActions.TryGetValue(saved.Action, out var axisAction) ||
                    !axisAction.IsAxis)
                {
                    continue;
                }
                _pttInput.SetAxisBinding(saved.Action, new AxisBinding
                {
                    DeviceGuid = saved.DeviceGuid,
                    Axis = saved.Axis,
                    Inverted = saved.Inverted,
                    DisplayName = saved.DisplayName
                });
            }
        }

        private void SetPttLabelUnbound(Label label)
        {
            label.Text = "Unbound";
            label.ForeColor = Theme.AccentOrange;
        }

        private void RefreshPttBindingLabels()
        {
            foreach (var row in _radioRows)
            {
                ApplyPttLabel(row.PttPrimaryLabel, _pttInput.GetBinding(row.Channel, PttSlot.Primary));
                ApplyPttLabel(row.PttSecondaryLabel, _pttInput.GetBinding(row.Channel, PttSlot.Secondary));
            }
        }

        private void ApplyPttLabel(Label label, PttBinding? binding)
        {
            if (binding == null)
            {
                SetPttLabelUnbound(label);
                return;
            }

            label.Text = CompactPttDisplayName(binding.DisplayName);
            label.ForeColor = Theme.AccentGreen;
        }

        private void ApplySavedSlot(PttSlotSettings saved, RadioChannel channel, PttSlot slot, Label label)
        {
            if (saved.Type == null) return;
            var binding = new PttBinding
            {
                Type = saved.Type.Value,
                KeyCode = saved.KeyCode,
                Modifiers = saved.Modifiers,
                DeviceGuid = saved.DeviceGuid,
                ButtonIndex = saved.ButtonIndex,
                DisplayName = saved.DisplayName
            };
            _pttInput.SetBinding(channel, slot, binding);
            ApplyPttLabel(label, binding);
        }

        private static PttBinding? FromSlotSettings(PttSlotSettings? saved)
        {
            if (saved?.Type == null) return null;
            return new PttBinding
            {
                Type = saved.Type.Value,
                KeyCode = saved.KeyCode,
                Modifiers = saved.Modifiers,
                DeviceGuid = saved.DeviceGuid,
                ButtonIndex = saved.ButtonIndex,
                DisplayName = saved.DisplayName
            };
        }

        private void SaveCurrentSettings()
        {
            _settings.ServerIp = _serverBox.Text;
            _settings.Port = (int)_portBox.Value;
            _settings.ServerPassword = _serverPasswordBox.Text;
            _settings.Callsign = _callsignBox.Text;
            _settings.PttReleaseDelayMs = _pttReleaseDelayMs;
            _settings.ControlLockEnabled = _controlLockEnabled;
            _settings.IcpToggle = ToSlotSettings(_pttInput.GetIcpToggleBinding());
            _settings.IcpX = _icpOverlay.Left;
            _settings.IcpY = _icpOverlay.Top;
            _settings.StatusBarEnabled = _statusOverlay.OverlayEnabled;
            // Leave the position null while auto-placed so the bar stays centred.
            _settings.StatusBarX = _statusOverlay.SavedPosition?.X;
            _settings.StatusBarY = _statusOverlay.SavedPosition?.Y;
            // Same rule for subtitles: null keeps them in the lower third of the screen.
            _settings.SubtitleX = _transcriptOverlay.SavedPosition?.X;
            _settings.SubtitleY = _transcriptOverlay.SavedPosition?.Y;
            // Sort by id so the settings file stays stable between saves.
            _settings.ActionBindings = _pttInput.GetActionBindings()
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new ActionBindingSettings
                {
                    Action = pair.Key,
                    Binding = ToSlotSettings(pair.Value)
                })
                .ToList();
            _settings.AxisBindings = _pttInput.GetAxisBindings()
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new AxisBindingSettings
                {
                    Action = pair.Key,
                    DeviceGuid = pair.Value.DeviceGuid,
                    Axis = pair.Value.Axis,
                    Inverted = pair.Value.Inverted,
                    DisplayName = pair.Value.DisplayName
                })
                .ToList();

            _settings.InputDeviceIndex = _inputDeviceBox.SelectedItem is DeviceItem inItem ? inItem.Index : -1;
            _settings.OutputDeviceIndex = _outputDeviceBox.SelectedItem is DeviceItem outItem ? outItem.Index : -1;
            _settings.PassthroughDeviceId = _passthroughDeviceBox.SelectedItem is EndpointItem passthroughItem
                ? passthroughItem.Id
                : null;
            _settings.PassthroughDeviceIndex = null;
            var ambienceTarget = (_applicationAmbienceBox.SelectedItem as ApplicationItem)?.Target;
            _settings.ApplicationAmbienceExecutablePath = ambienceTarget?.ExecutablePath;
            _settings.ApplicationAmbienceProcessName = ambienceTarget?.ProcessName ?? "";
            _settings.ApplicationAmbienceGain = _applicationAmbienceGainSlider.Value / 100f;
            _settings.PassthroughVolume = _passthroughVolumeSlider.Value / 100f;
            _settings.InputGain = _inputGainSlider.Value / 100f;
            _settings.InputClickVolume = _inputClickVolSlider.Value / 100f;
            _settings.TalkOverWarningVolume = _talkOverVolSlider.Value / 100f;
            _settings.OutputClickVolume = _outputClickVolSlider.Value / 100f;

            _settings.Radios.Clear();
            foreach (var row in _radioRows)
            {
                var primary = _pttInput.GetBinding(row.Channel, PttSlot.Primary);
                var secondary = _pttInput.GetBinding(row.Channel, PttSlot.Secondary);
                row.Channel.SetActiveFrequency((float)row.Freq.Value);
                row.Channel.SetActivePasscode(row.Passcode.Text);
                var presets = row.Channel.GetPresetSnapshot();

                _settings.Radios.Add(new RadioSettings
                {
                    Name = row.Channel.Name,
                    LocalName = row.Channel.LocalName,
                    Frequency = row.Channel.Frequency,
                    // Persist the slider level, not the power-gated value.
                    Volume = row.Vol.Value / 100f,
                    PoweredOn = row.Channel.IsPoweredOn,
                    Ear = row.Channel.Ear,
                    Passcode = row.Channel.Passcode,
                    SelectedChannel = row.Channel.SelectedChannel,
                    Channels = presets.Select(preset => new RadioPresetSettings
                    {
                        Channel = preset.Channel,
                        Name = preset.Name,
                        Frequency = preset.Frequency,
                        Passcode = preset.Passcode
                    }).ToList(),
                    HudColorArgb = row.Channel.HudColor.ToArgb(),
                    HudX = row.Channel.HudPosition?.X,
                    HudY = row.Channel.HudPosition?.Y,
                    PttPrimary = ToSlotSettings(primary),
                    PttSecondary = ToSlotSettings(secondary)
                });
            }

            _settings.Save();
        }

        private void ExportSettings()
        {
            SaveCurrentSettings();
            using var dialog = new SaveFileDialog
            {
                Title = "Export RadioRelay Settings",
                Filter = "RadioRelay settings (*.json)|*.json|All files (*.*)|*.*",
                DefaultExt = "json",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = AppSettings.ExportFileName
            };

            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var path = _settings.ExportToFile(dialog.FileName);
                LogSafe($"Settings exported to {path}");
            }
            catch (Exception ex)
            {
                LogSafe($"Settings export failed: {ex.Message}");
                ClientDiagnostics.Current?.LogException(ErrorCodes.ClientSettingsImportExportFailure, "settings export failed", ex);
            }
        }

        private void ImportSettings()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Import RadioRelay Settings",
                Filter = "RadioRelay settings (*.json)|*.json|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var imported = AppSettings.ImportFromFile(dialog.FileName);
                // Preserve machine-local settings while importing operational values.
                SaveCurrentSettings();
                _settings.CopyFrom(imported);
                ApplyImportedSettingsToUi();
                _settings.Save();
                LogSafe($"Settings imported from {dialog.FileName}");
            }
            catch (Exception ex)
            {
                LogSafe($"Settings import failed: {ex.Message}");
                ClientDiagnostics.Current?.LogException(ErrorCodes.ClientSettingsImportExportFailure, "settings import failed", ex);
            }
        }

        private void ApplyImportedSettingsToUi()
        {
            ApplyImportedConnectionSettingsToUi();
            ApplySavedRadioSettingsToExistingChannels();
            ApplyChannelSettingsToRows();
            ResubscribeIfConnected();
            foreach (var channel in _channels)
                _audioEngine?.OnChannelTuningChanged(channel);
        }

        private void ApplyImportedConnectionSettingsToUi()
        {
            _serverBox.Text = _settings.ServerIp;
            _serverPasswordBox.Text = _settings.ServerPassword;
            if (_settings.Port >= (int)_portBox.Minimum && _settings.Port <= (int)_portBox.Maximum)
                _portBox.Value = _settings.Port;
        }

        private void ApplyChannelSettingsToRows()
        {
            foreach (var row in _radioRows)
            {
                row.ApplyingPreset = true;
                try
                {
                    row.NameBox.Text = row.Channel.DisplayName;
                    PopulateChannelSelector(row.ChannelBox, row.Channel);
                    row.ChannelNameBox.Text = row.Channel.SelectedChannelName;
                    row.Freq.Value = (decimal)Math.Clamp(row.Channel.Frequency, (float)row.Freq.Minimum, (float)row.Freq.Maximum);
                    row.Vol.Value = Math.Clamp((int)Math.Round(row.Channel.Volume * 100), row.Vol.Minimum, row.Vol.Maximum);
                    row.VolumeValueLabel.Text = $"{row.Vol.Value}%";
                    row.Ear.SelectedItem = row.Channel.Ear;
                    row.Passcode.Text = row.Channel.Passcode;
                    UpdateEncryptState(row);
                    row.ColorButton.BackColor = row.Channel.HudColor;
                }
                finally
                {
                    row.ApplyingPreset = false;
                }
                row.UserCount = 0;
                _overlay.SetUserCount(row.Channel, 0);
                _statusOverlay.SetUserCount(row.Channel, 0);
                ApplyRadioPowerState(row);
            }
        }

        private static PttSlotSettings ToSlotSettings(PttBinding? binding) => new()
        {
            Type = binding?.Type,
            KeyCode = binding?.KeyCode ?? 0,
            Modifiers = binding?.Modifiers ?? PttModifiers.None,
            DeviceGuid = binding?.DeviceGuid ?? Guid.Empty,
            ButtonIndex = binding?.ButtonIndex ?? 0,
            DisplayName = binding?.DisplayName ?? ""
        };

        private void OnPttDown(RadioChannel channel)
        {
            if (!channel.IsPoweredOn) return;
            SetMicTestActive(false);

            CancelPttReleaseTimer(channel);
            _audioEngine?.SetTransmitting(channel, true);
        }

        private void SetMicTestActive(bool active)
        {
            _audioEngine?.SetMicTestActive(active);
            if (InvokeRequired)
            {
                PostToUi(UpdateMicTestButton);
                return;
            }

            UpdateMicTestButton();
        }

        private void UpdateMicTestButton()
        {
            bool isActive = _audioEngine?.IsMicTestActive == true;
            _testMicButton.Text = isActive ? "Stop Mic" : "Test Mic";
            _testMicButton.Emphasized = isActive;
            _testMicButton.BackColor = isActive ? Theme.AccentBlue : Theme.RaisedBackground;
            _testMicButton.ForeColor = isActive ? Color.White : Theme.Text;
            _testMicButton.Invalidate();
        }

        private void CancelPttReleaseTimer(RadioChannel channel)
        {
            lock (_pttReleaseTimerLock)
            {
                _pttReleaseGenerations.TryGetValue(channel, out var generation);
                _pttReleaseGenerations[channel] = generation + 1;
                if (!_pttReleaseTimers.Remove(channel, out var timer)) return;
                timer.Dispose();
            }
        }

        private void CompleteDelayedPttRelease(RadioChannel channel, long generation)
        {
            lock (_pttReleaseTimerLock)
            {
                if (!_pttReleaseGenerations.TryGetValue(channel, out var current) || current != generation)
                    return;
                if (_pttReleaseTimers.Remove(channel, out var timer))
                    timer.Dispose();
            }

            _audioEngine?.SetTransmitting(channel, false);
        }

        private void OnPttUp(RadioChannel channel)
        {
            if (!channel.IsPoweredOn)
            {
                CancelPttReleaseTimer(channel);
                _audioEngine?.SetTransmitting(channel, false);
                return;
            }

            if (_pttReleaseDelayMs <= 0)
            {
                _audioEngine?.SetTransmitting(channel, false);
                return;
            }
            // Capture a short release tail to preserve final speech.
            lock (_pttReleaseTimerLock)
            {
                if (_pttReleaseTimers.Remove(channel, out var existing))
                    existing.Dispose();
                _pttReleaseGenerations.TryGetValue(channel, out var previousGeneration);
                long generation = previousGeneration + 1;
                _pttReleaseGenerations[channel] = generation;
                _pttReleaseTimers[channel] = new System.Threading.Timer(
                    _ => RunBackgroundCallback(() => CompleteDelayedPttRelease(channel, generation)),
                    null,
                    _pttReleaseDelayMs,
                    Timeout.Infinite);
            }
        }

        private void StartPttCapture(RadioChannel channel, PttSlot slot, Button button, Label label)
        {
            if (_controlLockEnabled)
            {
                LogSafe("Unlock controls before changing PTT bindings.");
                return;
            }

            var originalText = button.Text;
            button.Text = "...";
            button.Enabled = false;

            _pttInput.StartCapture(channel, slot, binding =>
            {
                if (InvokeRequired) { PostToUi(() => ApplyCapturedBinding(channel, binding, button, label, originalText)); return; }
                ApplyCapturedBinding(channel, binding, button, label, originalText);
            });
        }

        private void StartIcpToggleCapture()
        {
            if (_controlLockEnabled)
            {
                LogSafe("Unlock controls before changing the ICP binding.");
                return;
            }

            _icpBindingButton.Text = "ICP ...";
            _icpBindingButton.Enabled = false;
            _pttInput.StartIcpToggleCapture(binding =>
            {
                if (InvokeRequired) { PostToUi(() => ApplyCapturedIcpBinding(binding)); return; }
                ApplyCapturedIcpBinding(binding);
            });
        }

        private void ApplyCapturedIcpBinding(PttBinding? binding)
        {
            _icpBindingButton.Enabled = !_controlLockEnabled;
            UpdateIcpBindingButton(binding);
            LogSafe(binding == null ? "ICP toggle binding cleared." : $"ICP toggle bound to {binding.DisplayName}");
            SaveCurrentSettings();
        }

        private void OpenKeybindingsWindow()
        {
            if (_controlLockEnabled)
            {
                LogSafe("Unlock controls before changing keybindings.");
                return;
            }

            ExitHudCustomizationMode();
            // Rebuild the catalog so slot labels show current radio and channel names.
            using var window = new KeybindingsForm(_pttInput, HotkeyActionCatalog.Build(_channels), _channels);
            window.BindingsChanged += (_, _) =>
            {
                // PTT is also shown on the radio cards, so mirror any change back.
                RefreshPttBindingLabels();
                SaveCurrentSettings();
            };
            window.ShowDialog(this);
            RefreshPttBindingLabels();
            SaveCurrentSettings();
        }

        private void HandleHotkeyAction(string actionId)
        {
            if (IsDisposed || Disposing) return;
            if (!_hotkeyActions.TryGetValue(actionId, out var action)) return;

            switch (action.Kind)
            {
                case HotkeyActionKind.RadioPowerToggle:
                    if (RadioRowAt(action.RadioIndex) is { } toggleRow)
                        SetRadioPower(toggleRow, !toggleRow.Channel.IsPoweredOn);
                    break;
                case HotkeyActionKind.RadioPowerOn:
                    if (RadioRowAt(action.RadioIndex) is { } onRow)
                        SetRadioPower(onRow, true);
                    break;
                case HotkeyActionKind.RadioPowerOff:
                    if (RadioRowAt(action.RadioIndex) is { } offRow)
                        SetRadioPower(offRow, false);
                    break;
                case HotkeyActionKind.RadioChannelSelect:
                    SelectChannelByHotkey(action);
                    break;
                case HotkeyActionKind.RadioVolumeUp:
                    AdjustVolumeByHotkey(action, HotkeyActionCatalog.VolumeStepPercent);
                    break;
                case HotkeyActionKind.RadioVolumeDown:
                    AdjustVolumeByHotkey(action, -HotkeyActionCatalog.VolumeStepPercent);
                    break;
                case HotkeyActionKind.IcpRadioSelect:
                    _icpOverlay.PressRadio(action.RadioIndex);
                    break;
                case HotkeyActionKind.IcpChannelSelect:
                    _icpOverlay.PressChannel(action.ChannelNumber);
                    break;
                case HotkeyActionKind.IcpEnter:
                    _icpOverlay.PressEnter();
                    break;
                case HotkeyActionKind.IcpExit:
                    _icpOverlay.PressExit();
                    break;
                case HotkeyActionKind.SubtitlesToggle:
                    SetSubtitlesEnabled(_transcription == null, allowSetupPrompt: false);
                    break;
                case HotkeyActionKind.SubtitlesOn:
                    SetSubtitlesEnabled(true, allowSetupPrompt: false);
                    break;
                case HotkeyActionKind.SubtitlesOff:
                    SetSubtitlesEnabled(false, allowSetupPrompt: false);
                    break;
                case HotkeyActionKind.TranscriptRecordToggle:
                    ToggleCommsRecording();
                    break;
            }
        }

        private void HandleAxisAction(string actionId, float value)
        {
            if (IsDisposed || Disposing) return;
            if (!_hotkeyActions.TryGetValue(actionId, out var action)) return;
            if (action.Kind != HotkeyActionKind.RadioVolumeAxis) return;

            var row = RadioRowAt(action.RadioIndex);
            if (row == null) return;

            // The axis spans the slider's whole range, so it reads like grabbing the slider.
            var span = row.Vol.Maximum - row.Vol.Minimum;
            var target = row.Vol.Minimum + (int)Math.Round(Math.Clamp(value, 0f, 1f) * span);
            target = Math.Clamp(target, row.Vol.Minimum, row.Vol.Maximum);
            if (target == row.Vol.Value) return;

            // Saving is deliberately left to shutdown; an axis sweep must not thrash the disk.
            row.Vol.Value = target;
        }

        private void SelectChannelByHotkey(HotkeyAction action)
        {
            var row = RadioRowAt(action.RadioIndex);
            if (row == null || row.Channel.SelectedChannel == action.ChannelNumber) return;

            ApplyRadioChannelSelection(row, action.ChannelNumber);
            LogSafe($"{row.Channel.DisplayName} tuned to channel {row.Channel.GetChannelDisplayName(action.ChannelNumber)}.");
        }

        private void AdjustVolumeByHotkey(HotkeyAction action, int stepPercent)
        {
            var row = RadioRowAt(action.RadioIndex);
            if (row == null) return;

            var next = Math.Clamp(row.Vol.Value + stepPercent, row.Vol.Minimum, row.Vol.Maximum);
            if (next == row.Vol.Value) return;

            // The slider's ValueChanged handler applies the change to the audio engine.
            row.Vol.Value = next;
            SaveCurrentSettings();
        }

        private RadioRow? RadioRowAt(int radioIndex) =>
            radioIndex >= 0 && radioIndex < _radioRows.Count ? _radioRows[radioIndex] : null;

        private void HandleGlobalEscape()
        {
            if (_hudEditMode)
            {
                ExitHudCustomizationMode();
                return;
            }

            if (_icpOverlay.Visible)
                _icpOverlay.HideAndReset();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_hudEditMode && keyData == Keys.Escape)
            {
                ExitHudCustomizationMode();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdateIcpBindingButton(PttBinding? binding)
        {
            _icpBindingButton.Text = binding == null
                ? "ICP Unbound"
                : $"ICP: {CompactIcpBindingName(binding)}";
            _icpBindingButton.BackColor = binding == null ? Theme.FieldBackground : Theme.TealDim;
        }

        internal static string CompactIcpBindingName(PttBinding binding) => binding.ShortName;

        private void ApplyRadioChannelSelection(RadioRow row, int channelNumber)
        {
            row.ApplyingPreset = true;
            try
            {
                row.Channel.SelectChannel(channelNumber);
                PopulateChannelSelector(row.ChannelBox, row.Channel);
                row.ChannelNameBox.Text = row.Channel.SelectedChannelName;
                row.Freq.Value = (decimal)Math.Clamp(row.Channel.Frequency, (float)row.Freq.Minimum, (float)row.Freq.Maximum);
                row.Passcode.Text = row.Channel.Passcode;
                UpdateEncryptState(row);
            }
            finally
            {
                row.ApplyingPreset = false;
            }

            row.UserCount = 0;
            row.UserCountLabel.Text = PresenceDisplay.FormatCount(0);
            row.UserCountLabel.ForeColor = Theme.MutedText;
            _overlay.SetUserCount(row.Channel, 0);
            _overlay.Invalidate();
            _statusOverlay.SetUserCount(row.Channel, 0);
            ResubscribeIfConnected();
            _audioEngine?.OnChannelTuningChanged(row.Channel);
            SaveCurrentSettings();
            PublishControlApiRadios();
        }

        private void ApplyCapturedBinding(
            RadioChannel channel,
            PttBinding? binding,
            Button button,
            Label label,
            string originalButtonText)
        {
            button.Text = originalButtonText;
            button.Enabled = true;
            ApplyPttLabel(label, binding);
            LogSafe(binding == null
                ? $"{channel.Name} PTT binding cleared."
                : $"{channel.Name} PTT bound to {binding.DisplayName}");
        }

        private PresenceSubscription[] BuildPresenceSubscriptions() =>
            _channels
                // Presence follows the power switch; a silent radio is still listening.
                .Where(c => c.IsPoweredOn)
                .Select(c => new PresenceSubscription
                {
                    Frequency = c.Frequency,
                    NetIdHash = c.SelectedNet.NetIdHash
                })
                .ToArray();

        private void ResubscribeIfConnected()
        {
            if (_relayClient?.IsConnected != true) return;

            try
            {
                _relayClient.Callsign = _callsignBox.Text;
                _relayClient.ServerPassword = _serverPasswordBox.Text;
                _relayClient.SendSubscribe(BuildPresenceSubscriptions());
            }
            catch (Exception ex)
            {
                LogSafe($"Resubscribe failed: {ex.Message}");
                ClientDiagnostics.Current?.LogException(ErrorCodes.ClientConnectFailure, "resubscribe failed from MainForm", ex);
            }
        }

        private void ToggleConnection()
        {
            RelayClient? currentClient;
            lock (_relayClientCallbackLock)
                currentClient = _relayClient;

            if (currentClient == null || !currentClient.IsConnected)
            {
                _connectionEstablished = false;
                var relayClient = new RelayClient(_identity) { Callsign = _callsignBox.Text };
                lock (_relayClientCallbackLock)
                    _relayClient = relayClient;
                relayClient.StatusChanged += message => OnRelayStatusChanged(relayClient, message);
                relayClient.AudioReceived += packet => OnRelayAudioReceived(relayClient, packet);
                relayClient.PresenceUpdated += counts => OnPresenceUpdated(relayClient, counts);
                relayClient.TotalUserCountUpdated += count => OnTotalUserCountUpdated(relayClient, count);
                relayClient.ConnectedClientNamesUpdated += names => OnConnectedClientNamesUpdated(relayClient, names);
                relayClient.ConnectionHealthChanged += healthy =>
                    OnConnectionHealthChanged(relayClient, healthy);

                try
                {
                    relayClient.Connect(_serverBox.Text, (int)_portBox.Value, _serverPasswordBox.Text);
                    relayClient.SendSubscribe(BuildPresenceSubscriptions());

                    _statusLabel.Text = "Connecting...";
                    _statusLabel.ForeColor = Theme.AccentOrange;
                    _connectButton.Text = "Disconnect";
                    SetConnectionStatus("connecting");
                }
                catch (Exception ex)
                {
                    lock (_relayClientCallbackLock)
                    {
                        if (ReferenceEquals(_relayClient, relayClient))
                            _relayClient = null;
                    }
                    relayClient.Dispose();
                    LogSafe($"Connect failed: {ex.Message}");
                    ClientDiagnostics.Current?.LogException(ErrorCodes.ClientConnectFailure, "connect failed from MainForm", ex);
                }
            }
            else
            {
                bool hadEstablishedConnection = _connectionEstablished;
                _connectionEstablished = false;
                lock (_relayClientCallbackLock)
                {
                    if (!ReferenceEquals(_relayClient, currentClient)) return;
                    _audioEngine?.SendActiveTransmissionEnds();
                    _relayClient = null;
                }
                currentClient.Dispose();
                _statusLabel.Text = "Disconnected";
                _statusLabel.ForeColor = Theme.AccentRed;
                _connectButton.Text = "Connect";
                SetConnectionStatus("disconnected");
                OnPresenceUpdated(Array.Empty<PresenceChannelCount>());
                OnTotalUserCountUpdated(0);
                OnConnectedClientNamesUpdated(Array.Empty<string>());
                if (hadEstablishedConnection) _audioEngine?.PlayDisconnectedBeep();
            }
        }

        private void OnRelayStatusChanged(RelayClient source, string message)
        {
            lock (_relayClientCallbackLock)
            {
                if (!ReferenceEquals(_relayClient, source)) return;
                if (InvokeRequired)
                {
                    PostToUi(() => OnRelayStatusChanged(source, message));
                    return;
                }

                LogSafe(message);
            }
        }

        private void OnRelayAudioReceived(RelayClient source, AudioPacket packet)
        {
            lock (_relayClientCallbackLock)
            {
                if (!ReferenceEquals(_relayClient, source)) return;
                _audioEngine?.OnAudioReceived(packet);
            }
        }

        private void OnPresenceUpdated(RelayClient source, PresenceChannelCount[] counts)
        {
            lock (_relayClientCallbackLock)
            {
                if (!ReferenceEquals(_relayClient, source)) return;
                if (InvokeRequired)
                {
                    PostToUi(() => OnPresenceUpdated(source, counts));
                    return;
                }

                OnPresenceUpdated(counts);
            }
        }

        private void OnTotalUserCountUpdated(RelayClient source, int count)
        {
            lock (_relayClientCallbackLock)
            {
                if (!ReferenceEquals(_relayClient, source)) return;
                if (InvokeRequired)
                {
                    PostToUi(() => OnTotalUserCountUpdated(source, count));
                    return;
                }

                OnTotalUserCountUpdated(count);
            }
        }

        private void OnConnectedClientNamesUpdated(RelayClient source, string[] names)
        {
            lock (_relayClientCallbackLock)
            {
                if (!ReferenceEquals(_relayClient, source)) return;
                if (InvokeRequired)
                {
                    PostToUi(() => OnConnectedClientNamesUpdated(source, names));
                    return;
                }

                OnConnectedClientNamesUpdated(names);
            }
        }

        private void OnPresenceUpdated(PresenceChannelCount[] counts)
        {
            if (InvokeRequired) { PostToUi(() => OnPresenceUpdated(counts)); return; }

            counts ??= Array.Empty<PresenceChannelCount>();
            _lastPresenceCounts = counts;

            foreach (var row in _radioRows)
            {
                int count = PresenceDisplay.CountFor(row.Channel, counts);
                row.UserCount = count;
                row.UserCountLabel.Text = PresenceDisplay.FormatCount(count);
                row.UserCountLabel.ForeColor = count > 0 ? Theme.AccentGreen : Theme.MutedText;
                _overlay.SetUserCount(row.Channel, count);
                _statusOverlay.SetUserCount(row.Channel, count);
                var membership = counts.FirstOrDefault(item =>
                    item.Matches(row.Channel.Frequency, row.Channel.SelectedNet.NetIdHash));
                _membershipToolTip.SetMembership(
                    row.UserCountLabel,
                    $"{row.Channel.DisplayName} Members",
                    membership.ClientNames);
            }

            PublishControlApiPresence();
        }

        private void OnTotalUserCountUpdated(int count)
        {
            if (InvokeRequired) { PostToUi(() => OnTotalUserCountUpdated(count)); return; }
            var safeCount = Math.Max(0, count);
            _lastTotalUserCount = safeCount;
            _serverUserCountLabel.Text = safeCount == 1 ? "1 user" : $"{safeCount} users";
            _serverUserCountLabel.ForeColor = safeCount > 0 ? Theme.AccentGreen : Theme.MutedText;
        }

        private void OnConnectedClientNamesUpdated(string[] names)
        {
            if (InvokeRequired) { PostToUi(() => OnConnectedClientNamesUpdated(names)); return; }

            var sortedNames = (names ?? Array.Empty<string>())
                .Select(name => string.IsNullOrWhiteSpace(name) ? "(no callsign)" : name.Trim())
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(name => name, StringComparer.Ordinal)
                .ToArray();
            _membershipToolTip.SetMembership(
                _serverUserCountLabel,
                "Server Members",
                sortedNames);
        }

        private void OnConnectionHealthChanged(RelayClient source, bool healthy)
        {
            if (InvokeRequired)
            {
                // End epochs synchronously before server deregistration.
                lock (_relayClientCallbackLock)
                {
                    if (!ReferenceEquals(_relayClient, source)) return;
                    if (!healthy)
                        _audioEngine?.SendActiveTransmissionEnds();
                }
                PostToUi(() => ApplyConnectionHealthChanged(
                    source,
                    healthy,
                    transmissionEndsAlreadySent: !healthy));
                return;
            }

            lock (_relayClientCallbackLock)
            {
                if (!ReferenceEquals(_relayClient, source)) return;
            }
            ApplyConnectionHealthChanged(source, healthy, transmissionEndsAlreadySent: false);
        }

        private void ApplyConnectionHealthChanged(
            RelayClient source,
            bool healthy,
            bool transmissionEndsAlreadySent)
        {
            if (!ReferenceEquals(_relayClient, source) || !source.IsConnected) return;
            if (healthy && !source.IsHealthy) return;

            if (healthy)
            {
                bool wasEstablished = _connectionEstablished;
                _connectionEstablished = true;
                _statusLabel.Text = "Connected";
                _statusLabel.ForeColor = Theme.AccentGreen;
                SetConnectionStatus("connected");
                if (!wasEstablished)
                {
                    _audioEngine?.PlayConnectedBeep();
                    ResubscribeIfConnected();
                    _audioEngine?.RestartActiveTransmissionStreams();
                }
                LogSafe(wasEstablished ? "Connection restored." : "Connection established.");
            }
            else
            {
                bool hadEstablishedConnection = _connectionEstablished;
                _connectionEstablished = false;
                if (!transmissionEndsAlreadySent)
                    _audioEngine?.SendActiveTransmissionEnds();
                if (hadEstablishedConnection) _audioEngine?.PlayDisconnectedBeep();
                _statusLabel.Text = "Error";
                _statusLabel.ForeColor = Theme.AccentRed;
                SetConnectionStatus("error");
                OnPresenceUpdated(Array.Empty<PresenceChannelCount>());
                OnTotalUserCountUpdated(0);
                OnConnectedClientNamesUpdated(Array.Empty<string>());
                LogSafe("No response from server.");
            }
        }

        private void LogSafe(string message)
        {
            if (InvokeRequired) { PostToUi(() => LogSafe(message)); return; }
            ClientDiagnostics.Current?.LogLifecycle(ErrorCodes.ClientFormShown, message);
            _logBox.Items.Add($"{DateTime.Now:T}  {message}");
            if (_logBox.Items.Count > 0) _logBox.TopIndex = _logBox.Items.Count - 1;
            PublishControlApiLog(message);
        }

        private void PostToUi(Action action)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke(action);
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private static void RunBackgroundCallback(Action action)
        {
            try { action(); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            catch { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ClientDiagnostics.Current?.LogLifecycle(ErrorCodes.ClientFormClosed, "main form closed");
            // Stopped first so no control command arrives while the client tears down.
            StopControlApi();
            _updateCheckCancellation.Cancel();
            _updateCheckCancellation.Dispose();
            SaveCurrentSettings();

            lock (_pttReleaseTimerLock)
            {
                foreach (var timer in _pttReleaseTimers.Values) timer.Dispose();
                _pttReleaseTimers.Clear();
                _pttReleaseGenerations.Clear();
            }
            RelayClient? relayClient;
            lock (_relayClientCallbackLock)
            {
                _audioEngine?.SendActiveTransmissionEnds();
                relayClient = _relayClient;
                _relayClient = null;
            }
            relayClient?.Dispose();

            // Detach the tap, close the log, then stop the engine, all before the audio
            // engine goes: no frame may enter a pipeline that is being torn down, and a
            // half-written comms log would lose the end of the session.
            if (_audioEngine != null) _audioEngine.VoiceTap = null;
            StopCommsRecording(announce: false);
            _transcription?.Dispose();
            _transcription = null;

            _audioEngine?.Dispose();
            _pttInput.Dispose();
            _overlay.Close();
            _overlay.Dispose();
            _icpOverlay.Close();
            _icpOverlay.Dispose();
            _statusOverlay.Close();
            _statusOverlay.Dispose();
            _transcriptOverlay.Close();
            _transcriptOverlay.Dispose();
            _membershipToolTip.Dispose();
            base.OnFormClosed(e);
        }

        private readonly struct DeviceItem
        {
            public readonly int Index;
            public readonly string Name;
            public DeviceItem(int index, string name) { Index = index; Name = name; }
            public override string ToString() => Name;
        }

        private sealed class ApplicationItem
        {
            public ApplicationAudioTarget? Target { get; }
            private string Name { get; }

            public ApplicationItem(ApplicationAudioTarget? target, string name)
            {
                Target = target;
                Name = name;
            }

            public override string ToString() => Name;
        }

        private readonly struct EndpointItem
        {
            public readonly string? Id;
            public readonly string Name;
            public EndpointItem(string? id, string name) { Id = id; Name = name; }
            public override string ToString() => Name;
        }
    }
}
