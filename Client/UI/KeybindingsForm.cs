using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.UI
{
    /// <summary>
    /// Binds keyboard, mouse, and joystick inputs to radio channel selection,
    /// radio volume, and ICP panel actions.
    /// </summary>
    public sealed class KeybindingsForm : ModernWindowForm
    {
        private const int PreferredWindowWidth = MainFormLayoutPolicy.FixedWindowWidth;
        private const int PreferredContentWidth = MainFormLayoutPolicy.MaxContentWidth;
        private const int PreferredWindowHeight = 760;
        private const int MinimumWindowHeight = 420;
        private const int SlotColumns = 2;
        private const int SlotHeight = 30;
        private const int CardHeaderHeight = 26;
        private const int CardPadding = 16;
        private const int Gap = 8;

        private const string IdleHint =
            "Click a slot, then press any key, mouse button, or joystick button. Hold Ctrl, Alt, or Shift for a combination. Esc clears the slot.";
        private const string CaptureHint =
            "Listening... press the input to bind, optionally with Ctrl/Alt/Shift held, or Esc to clear this slot.";
        private const string AxisCaptureHint =
            "Move an axis toward the position you want as maximum volume, or Esc to clear this slot.";

        private sealed class BindingSlot
        {
            public required HotkeyAction Action;
            public required ModernButton Button;
        }

        private readonly PttInputManager _input;
        private readonly IReadOnlyList<HotkeyAction> _actions;
        private readonly IReadOnlyList<RadioChannel> _radios;
        private readonly List<BindingSlot> _slots = new();
        private readonly Label _hintLabel = new();
        private readonly ModernButton _clearAllButton = new() { Text = "Clear All" };
        private readonly ModernButton _closeButton = new() { Text = "Close" };
        private readonly TableLayoutPanel _page = new()
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        private readonly ModernScrollHost _scrollHost = new()
        {
            Dock = DockStyle.Fill,
            MinimumContentWidth = PreferredContentWidth,
            MaximumContentWidth = PreferredContentWidth,
            ContentPadding = new Padding(MainFormLayoutPolicy.HorizontalMargin, 12, MainFormLayoutPolicy.HorizontalMargin, 12)
        };

        private BindingSlot? _capturingSlot;
        private bool _suppressNextEscapeClose;
        private bool _layoutInProgress;
        private bool _initialDpiSizeApplied;

        /// <summary>
        /// Raised after a binding is assigned, cleared, or reset so the owner can persist settings.
        /// </summary>
        public event EventHandler? BindingsChanged;

        public KeybindingsForm(
            PttInputManager input,
            IReadOnlyList<HotkeyAction> actions,
            IReadOnlyList<RadioChannel> radios)
        {
            _input = input;
            _actions = actions;
            _radios = radios;

            Text = "RadioRelay Keybindings";
            TitleBar.Title = "Keybindings";
            TitleBar.Subtitle = "channels / volume / icp";
            TitleBar.MaximizeAvailable = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            MaximizeBox = false;
            CanResizeHorizontally = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Font = Theme.BodyFont;
            DoubleBuffered = true;
            KeyPreview = true;
            Width = PreferredWindowWidth;
            Height = PreferredWindowHeight;
            MinimumSize = new Size(PreferredWindowWidth, MinimumWindowHeight);
            MaximumSize = new Size(PreferredWindowWidth, MainFormLayoutPolicy.MaximumWindowHeight);

            // Add the filling scroll host first so the docked strips claim their edges.
            ContentHost.Controls.Add(_scrollHost);
            ContentHost.Controls.Add(CreateHintStrip());
            ContentHost.Controls.Add(CreateActionStrip());

            BuildPage();
            RefreshSlots();

            _clearAllButton.Click += (_, _) => ClearAllBindings();
            _closeButton.Click += (_, _) => Close();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDpiWindowConstraints();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FinalizeFixedWidthLayout();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpiWindowConstraints();
            FinalizeFixedWidthLayout();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.Escape)
            {
                _suppressNextEscapeClose = false;
                return base.ProcessCmdKey(ref msg, keyData);
            }

            // A capture still in flight owns Escape as "clear this slot".
            if (_capturingSlot != null) return base.ProcessCmdKey(ref msg, keyData);

            // The input hook clears the slot before the key reaches the window, so
            // that same press must not fall through to closing the window.
            if (_suppressNextEscapeClose)
            {
                _suppressNextEscapeClose = false;
                return true;
            }

            Close();
            return true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_capturingSlot != null)
            {
                _input.CancelCapture();
                _capturingSlot = null;
            }
            base.OnFormClosed(e);
        }

        private Control CreateHintStrip()
        {
            _hintLabel.Dock = DockStyle.Fill;
            _hintLabel.AutoSize = false;
            _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
            _hintLabel.Font = Theme.SmallMonoFont;
            _hintLabel.ForeColor = Theme.HeaderText;
            _hintLabel.Text = IdleHint;

            var strip = new Panel
            {
                Dock = DockStyle.Top,
                Height = 34,
                BackColor = Theme.Background,
                Padding = new Padding(MainFormLayoutPolicy.HorizontalMargin, 8, MainFormLayoutPolicy.HorizontalMargin, 0)
            };
            strip.Controls.Add(_hintLabel);
            return strip;
        }

        private Control CreateActionStrip()
        {
            foreach (var button in new[] { _clearAllButton, _closeButton })
            {
                button.Height = 32;
                button.Width = 110;
                button.Margin = Padding.Empty;
                button.ForeColor = Theme.Text;
                button.BackColor = Theme.RaisedBackground;
            }

            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Theme.Background,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            row.Controls.Add(_clearAllButton, 0, 0);
            row.Controls.Add(_closeButton, 2, 0);

            var strip = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                BackColor = Theme.Background,
                Padding = new Padding(MainFormLayoutPolicy.HorizontalMargin, 10, MainFormLayoutPolicy.HorizontalMargin, 10)
            };
            strip.Controls.Add(row);
            return strip;
        }

        private void BuildPage()
        {
            _page.RowCount = 0;
            _page.RowStyles.Clear();
            _page.Controls.Clear();
            _slots.Clear();

            _page.Width = PreferredContentWidth;
            _page.BackColor = Theme.Background;
            _page.Margin = Padding.Empty;
            _scrollHost.Content = _page;

            // Preserve catalog order so radios stay above the shared ICP group.
            foreach (var group in _actions.GroupBy(action => action.Group))
            {
                var card = CreateGroupCard(group.Key, group.ToArray());
                card.Margin = new Padding(0, 0, 0, 10);
                _page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _page.Controls.Add(card, 0, _page.RowCount++);
            }

            _page.PerformLayout();
            _scrollHost.RefreshScrollMetrics();
        }

        private ModernCard CreateGroupCard(string groupName, IReadOnlyList<HotkeyAction> actions)
        {
            var slotRows = (actions.Count + SlotColumns - 1) / SlotColumns;
            var card = new ModernCard
            {
                Width = PreferredContentWidth,
                // 16px of vertical padding plus a little slack under the last row.
                Height = CardHeaderHeight + slotRows * SlotHeight + 24,
                FillColor = Theme.CardBackground,
                BorderColor = Theme.Border,
                CornerRadius = 12,
                Padding = new Padding(CardPadding, 8, CardPadding, 8),
                ColumnCount = 1,
                RowCount = 2
            };
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, CardHeaderHeight));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            card.Controls.Add(CreateGroupHeader(groupName, $"{actions.Count} actions"), 0, 0);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = SlotColumns * 2 - 1,
                // One spare row soaks up leftover height so every slot row stays exact.
                RowCount = slotRows + 1,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            for (var column = 0; column < SlotColumns; column++)
            {
                if (column > 0) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap * 2));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / SlotColumns));
            }
            for (var row = 0; row < slotRows; row++)
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, SlotHeight));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            for (var index = 0; index < actions.Count; index++)
            {
                var slot = CreateSlot(actions[index], out var cell);
                _slots.Add(slot);
                // Fill each column top to bottom so a group reads as two lists.
                var column = index / slotRows;
                var row = index % slotRows;
                grid.Controls.Add(cell, column * 2, row);
            }

            card.Controls.Add(grid, 0, 1);
            return card;
        }

        private static TableLayoutPanel CreateGroupHeader(string title, string subtitle)
        {
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(
                new Label
                {
                    Text = title,
                    Dock = DockStyle.Fill,
                    AutoSize = false,
                    AutoEllipsis = true,
                    ForeColor = Theme.Text,
                    Font = Theme.SectionTitleFont,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Margin = Padding.Empty
                },
                0,
                0);
            header.Controls.Add(
                new Label
                {
                    Text = subtitle.ToUpperInvariant(),
                    AutoSize = true,
                    Anchor = AnchorStyles.Right,
                    ForeColor = Theme.HeaderText,
                    Font = Theme.SmallMonoFont,
                    Margin = new Padding(10, 0, 0, 0)
                },
                1,
                0);
            return header;
        }

        private BindingSlot CreateSlot(HotkeyAction action, out TableLayoutPanel cell)
        {
            var label = new Label
            {
                Text = action.DisplayName,
                // A one-line height plus left/right anchoring keeps long channel
                // names on a single ellipsized line so both columns stay aligned.
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Height = 18,
                AutoSize = false,
                AutoEllipsis = true,
                ForeColor = Theme.MutedText,
                Font = Theme.BodyFont,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty
            };

            var button = new ModernButton
            {
                Dock = DockStyle.Fill,
                Height = 24,
                CornerRadius = 6,
                Font = Theme.SmallMonoFont,
                Margin = new Padding(0, 3, 0, 3),
                AccessibleName = $"{action.Group} {action.DisplayName} binding"
            };

            var slot = new BindingSlot { Action = action, Button = button };
            button.Click += (_, _) => BeginCapture(slot);

            cell = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            cell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            cell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Gap));
            cell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
            cell.Controls.Add(label, 0, 0);
            cell.Controls.Add(button, 2, 0);
            return slot;
        }

        private RadioChannel? RadioFor(HotkeyAction action) =>
            action.RadioIndex >= 0 && action.RadioIndex < _radios.Count ? _radios[action.RadioIndex] : null;

        private static PttSlot PttSlotFor(HotkeyAction action) =>
            action.Kind == HotkeyActionKind.RadioPttPrimary ? PttSlot.Primary : PttSlot.Secondary;

        private void BeginCapture(BindingSlot slot)
        {
            if (_capturingSlot != null) return;

            _capturingSlot = slot;
            slot.Button.Text = "...";
            slot.Button.BackColor = Theme.AccentBlue;
            slot.Button.ForeColor = Color.White;
            SetHint(slot.Action.IsAxis ? AxisCaptureHint : CaptureHint, Theme.AccentBlue);
            // Keep stray Space/Enter presses from re-entering capture on another slot.
            SetSlotsEnabled(false);

            // A null result means Escape cleared the slot rather than binding it.
            if (slot.Action.IsAxis)
            {
                _input.StartAxisCapture(slot.Action.Id, binding => FinishCapture(binding == null));
            }
            else if (slot.Action.IsPtt && RadioFor(slot.Action) is { } radio)
            {
                _input.StartCapture(radio, PttSlotFor(slot.Action), binding => FinishCapture(binding == null));
            }
            else
            {
                _input.StartActionCapture(slot.Action.Id, binding => FinishCapture(binding == null));
            }
        }

        private void FinishCapture(bool clearedByEscape)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) BeginInvoke(() => CompleteCapture(clearedByEscape));
                else CompleteCapture(clearedByEscape);
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void CompleteCapture(bool clearedByEscape)
        {
            if (IsDisposed || Disposing) return;

            _capturingSlot = null;
            _suppressNextEscapeClose = clearedByEscape;
            SetSlotsEnabled(true);
            RefreshSlots();
            BindingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ClearAllBindings()
        {
            if (_capturingSlot != null) return;

            foreach (var slot in _slots)
            {
                if (slot.Action.IsAxis) _input.SetAxisBinding(slot.Action.Id, null);
                else if (slot.Action.IsPtt && RadioFor(slot.Action) is { } radio)
                    _input.SetBinding(radio, PttSlotFor(slot.Action), null);
                else if (slot.Action.IsHotkey) _input.SetActionBinding(slot.Action.Id, null);
            }

            RefreshSlots();
            BindingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SetSlotsEnabled(bool enabled)
        {
            foreach (var slot in _slots)
            {
                if (ReferenceEquals(slot, _capturingSlot)) continue;
                slot.Button.Enabled = enabled;
            }
            _clearAllButton.Enabled = enabled;
        }

        private void RefreshSlots()
        {
            // Axis and button bindings share one namespace so either kind can conflict.
            var labels = new Dictionary<string, string?>(StringComparer.Ordinal);
            var inputKeys = new Dictionary<string, string?>(StringComparer.Ordinal);
            var inputUsage = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var slot in _slots)
            {
                var id = slot.Action.Id;
                if (slot.Action.IsAxis)
                {
                    var axis = _input.GetAxisBinding(id);
                    labels[id] = axis?.ShortName;
                    inputKeys[id] = axis?.InputKey;
                }
                else
                {
                    // PTT lives on the radio; every other slot is a hotkey action.
                    var binding = slot.Action.IsPtt
                        ? RadioFor(slot.Action) is { } radio
                            ? _input.GetBinding(radio, PttSlotFor(slot.Action))
                            : null
                        : _input.GetActionBinding(id);
                    labels[id] = binding?.ShortName;
                    inputKeys[id] = binding?.InputKey;
                }

                var key = inputKeys[id];
                if (key == null) continue;
                inputUsage.TryGetValue(key, out var used);
                inputUsage[key] = used + 1;
            }

            var conflicts = 0;
            foreach (var slot in _slots)
            {
                var id = slot.Action.Id;
                var label = labels[id];
                if (label == null)
                {
                    slot.Button.Text = slot.Action.IsAxis ? "No axis" : "Unbound";
                    slot.Button.BackColor = Theme.RaisedBackground;
                    slot.Button.ForeColor = Theme.FaintText;
                    continue;
                }

                var shared = inputUsage[inputKeys[id]!] > 1;
                if (shared) conflicts++;
                slot.Button.Text = label;
                slot.Button.BackColor = shared ? Theme.AmberDim : Theme.TealDim;
                slot.Button.ForeColor = shared ? Theme.AccentOrange : Theme.Text;
            }

            if (conflicts > 0)
                SetHint($"{conflicts} slots share an input with another action. {IdleHint}", Theme.AccentOrange);
            else
                SetHint(IdleHint, Theme.HeaderText);
        }

        private void SetHint(string text, Color color)
        {
            _hintLabel.Text = text;
            _hintLabel.ForeColor = color;
        }

        private void ApplyDpiWindowConstraints()
        {
            var scaledWidth = MainFormLayoutPolicy.ScaleLogical(PreferredWindowWidth, DeviceDpi);
            var scaledMinimumHeight = MainFormLayoutPolicy.ScaleLogical(MinimumWindowHeight, DeviceDpi);
            MinimumSize = new Size(scaledWidth, scaledMinimumHeight);
            MaximumSize = new Size(scaledWidth, MainFormLayoutPolicy.MaximumWindowHeight);
            if (WindowState == FormWindowState.Normal && Width != scaledWidth)
                Width = scaledWidth;

            if (_initialDpiSizeApplied) return;
            _initialDpiSizeApplied = true;
            var preferredHeight = MainFormLayoutPolicy.ScaleLogical(PreferredWindowHeight, DeviceDpi);
            var workingHeight = Math.Max(scaledMinimumHeight, Screen.FromControl(this).WorkingArea.Height - 20);
            Height = Math.Min(preferredHeight, workingHeight);
        }

        private void FinalizeFixedWidthLayout()
        {
            if (_layoutInProgress || IsDisposed || Disposing) return;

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
                    // Group cards use explicit widths; apply final geometry after DPI creation.
                    var scaledContentWidth = MainFormLayoutPolicy.ScaleLogical(PreferredContentWidth, DeviceDpi);
                    _page.Width = scaledContentWidth;
                    foreach (var child in children)
                    {
                        if (child.Width != scaledContentWidth)
                            child.Width = scaledContentWidth;
                    }
                }
                finally
                {
                    foreach (var child in children)
                        child.ResumeLayout(performLayout: true);
                    _page.ResumeLayout(performLayout: true);
                }

                _scrollHost.RefreshScrollMetrics();
            }
            finally
            {
                _layoutInProgress = false;
            }
        }
    }
}
