using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Client.UI
{
    /// <summary>
    /// Picks a speech model, downloads it, and points at the comms log folder.
    /// <para>
    /// Opened from the Subtitles button when no model is installed yet, so the first
    /// run explains the download instead of silently failing.
    /// </para>
    /// </summary>
    public sealed class TranscriptionSetupForm : ModernWindowForm
    {
        private const int PreferredWindowWidth = 560;
        private const int PreferredWindowHeight = 420;
        private const int PagePadding = 18;
        private const int Gap = 10;

        private readonly WhisperModelStore _store;
        private readonly TranscriptionOptions _options;

        private readonly DarkComboBox _tierBox = new() { Dock = DockStyle.Fill };
        private readonly Label _summaryLabel = new();
        private readonly Label _statusLabel = new();
        private readonly ModernProgressBar _progress = new() { Dock = DockStyle.Fill, Visible = false };
        private readonly ModernButton _downloadButton = new() { Text = "Download" };
        private readonly ModernButton _importButton = new() { Text = "Use Existing File…" };
        private readonly ModernButton _openLogsButton = new() { Text = "Open Comms Logs" };
        private readonly ModernButton _closeButton = new() { Text = "Close" };

        private CancellationTokenSource? _downloadCancellation;

        /// <summary>Model tier chosen in this dialog, once it is installed and verified.</summary>
        public string? InstalledTierId { get; private set; }

        public TranscriptionSetupForm(WhisperModelStore store, TranscriptionOptions options)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _options = options ?? throw new ArgumentNullException(nameof(options));

            Text = "RadioRelay Subtitles";
            TitleBar.Title = "Subtitles";
            TitleBar.Subtitle = "speech to text";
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
            MinimumSize = new Size(PreferredWindowWidth, 320);

            ContentHost.Controls.Add(BuildBody());

            PopulateTiers();
            WireEvents();
            RefreshState();
        }

        private Control BuildBody()
        {
            var page = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = new Padding(PagePadding),
                BackColor = Theme.Background
            };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            page.Controls.Add(Caption(
                "Transcription runs entirely on this machine. Nothing you say and nothing " +
                "you hear is sent anywhere. A speech model has to be downloaded once."));
            page.Controls.Add(SectionLabel("Model"));
            page.Controls.Add(_tierBox);

            _summaryLabel.AutoSize = false;
            _summaryLabel.Height = 34;
            _summaryLabel.Dock = DockStyle.Top;
            _summaryLabel.ForeColor = Theme.MutedText;
            _summaryLabel.Font = Theme.BodyFont;
            page.Controls.Add(_summaryLabel);

            _progress.Height = 10;
            _progress.Margin = new Padding(0, Gap, 0, 0);
            page.Controls.Add(_progress);

            _statusLabel.AutoSize = false;
            _statusLabel.Height = 40;
            _statusLabel.Dock = DockStyle.Top;
            _statusLabel.ForeColor = Theme.Text;
            _statusLabel.Font = Theme.BodyFont;
            page.Controls.Add(_statusLabel);

            page.Controls.Add(BuildButtonRow());
            return page;
        }

        private Control BuildButtonRow()
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 4,
                Height = 40,
                Margin = new Padding(0, Gap, 0, 0),
                BackColor = Color.Transparent
            };

            for (int i = 0; i < 4; i++)
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

            foreach (var button in new[] { _downloadButton, _importButton, _openLogsButton, _closeButton })
            {
                button.Font = Theme.ButtonFont;
                button.ForeColor = Theme.Text;
                button.BackColor = Theme.FieldBackground;
                button.Dock = DockStyle.Fill;
                button.Margin = new Padding(0, 0, Gap, 0);
                button.Height = 30;
            }

            _closeButton.Margin = new Padding(0);
            row.Controls.Add(_downloadButton, 0, 0);
            row.Controls.Add(_importButton, 1, 0);
            row.Controls.Add(_openLogsButton, 2, 0);
            row.Controls.Add(_closeButton, 3, 0);
            return row;
        }

        private static Label Caption(string text) => new()
        {
            Text = text,
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 56,
            ForeColor = Theme.MutedText,
            Font = Theme.BodyFont
        };

        private static Label SectionLabel(string text) => new()
        {
            Text = text,
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 22,
            ForeColor = Theme.HeaderText,
            Font = Theme.SectionTitleFont
        };

        private void PopulateTiers()
        {
            foreach (var tier in WhisperModelCatalog.Tiers)
                _tierBox.Items.Add($"{tier.DisplayName} — {tier.SizeText}");

            var current = WhisperModelCatalog.Resolve(_options.Model);
            _tierBox.SelectedIndex = WhisperModelCatalog.Tiers
                .Select((t, i) => (t, i))
                .First(pair => pair.t.Id == current.Id).i;
        }

        private void WireEvents()
        {
            _tierBox.SelectedIndexChanged += (_, _) => RefreshState();
            _downloadButton.Click += async (_, _) => await OnDownloadAsync();
            _importButton.Click += (_, _) => ImportExistingModel();
            _openLogsButton.Click += (_, _) => OpenLogsFolder();
            _closeButton.Click += (_, _) => Close();
        }

        private WhisperModelTier SelectedTier =>
            WhisperModelCatalog.Tiers[Math.Clamp(_tierBox.SelectedIndex, 0, WhisperModelCatalog.Tiers.Count - 1)];

        private bool IsDownloading => _downloadCancellation != null;

        private void RefreshState()
        {
            var tier = SelectedTier;
            _summaryLabel.Text = tier.Summary;

            if (IsDownloading)
            {
                _downloadButton.Text = "Cancel";
                _tierBox.Enabled = false;
                _importButton.Enabled = false;
                return;
            }

            _tierBox.Enabled = true;
            _importButton.Enabled = true;
            _progress.Visible = false;

            if (_store.IsInstalled(tier))
            {
                InstalledTierId = tier.Id;
                _downloadButton.Text = "Installed";
                _downloadButton.Enabled = false;
                _statusLabel.ForeColor = Theme.AccentGreen;
                _statusLabel.Text = $"{tier.DisplayName} is installed and ready.";
            }
            else
            {
                _downloadButton.Text = "Download";
                _downloadButton.Enabled = true;
                _statusLabel.ForeColor = Theme.MutedText;
                _statusLabel.Text = File.Exists(_store.PartialPath(tier))
                    ? $"A partial download is on disk; downloading will resume it."
                    : $"{tier.DisplayName} has not been downloaded yet ({tier.SizeText}).";
            }
        }

        private async Task OnDownloadAsync()
        {
            if (IsDownloading)
            {
                // Cancelling keeps the partial file so the next attempt resumes.
                _downloadCancellation!.Cancel();
                return;
            }

            var tier = SelectedTier;
            var cancellation = new CancellationTokenSource();
            _downloadCancellation = cancellation;

            _progress.Visible = true;
            _progress.Fraction = 0;
            _statusLabel.ForeColor = Theme.Text;
            _statusLabel.Text = $"Starting {tier.DisplayName} download…";
            RefreshState();

            var progress = new Progress<ModelDownloadProgress>(report =>
            {
                _progress.Fraction = report.Fraction;
                _statusLabel.Text = report.Describe();
            });

            try
            {
                var downloader = new WhisperModelDownloader(_store);
                var result = await downloader.DownloadAsync(tier, progress, cancellation.Token);

                if (result.Success)
                {
                    InstalledTierId = tier.Id;
                    _options.Model = tier.Id;
                    _statusLabel.ForeColor = Theme.AccentGreen;
                    _statusLabel.Text = $"{tier.DisplayName} is installed and ready.";
                }
                else
                {
                    _statusLabel.ForeColor = Theme.AccentRed;
                    _statusLabel.Text = result.Error;
                }
            }
            catch (OperationCanceledException)
            {
                _statusLabel.ForeColor = Theme.MutedText;
                _statusLabel.Text = "Download cancelled. Progress was kept and will resume.";
            }
            finally
            {
                cancellation.Dispose();
                _downloadCancellation = null;
                RefreshState();
            }
        }

        /// <summary>
        /// Escape hatch for offline machines and anyone who already has a ggml file.
        /// The copy is still verified, so an unusable file is caught here.
        /// </summary>
        private void ImportExistingModel()
        {
            var tier = SelectedTier;
            using var dialog = new OpenFileDialog
            {
                Title = $"Select {tier.FileName}",
                Filter = "Whisper models (*.bin)|*.bin|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                _store.EnsureDirectories();
                var destination = _store.ModelPath(tier);
                if (!string.Equals(dialog.FileName, destination, StringComparison.OrdinalIgnoreCase))
                    File.Copy(dialog.FileName, destination, overwrite: true);

                _statusLabel.ForeColor = Theme.Text;
                _statusLabel.Text = "Verifying…";
                Application.DoEvents();

                if (_store.VerifyAsync(tier, CancellationToken.None).GetAwaiter().GetResult())
                {
                    InstalledTierId = tier.Id;
                    _options.Model = tier.Id;
                }
                else
                {
                    _store.Remove(tier);
                    _statusLabel.ForeColor = Theme.AccentRed;
                    _statusLabel.Text = $"That file is not {tier.FileName}, or it is damaged.";
                    return;
                }
            }
            catch (Exception ex)
            {
                _statusLabel.ForeColor = Theme.AccentRed;
                _statusLabel.Text = ex.Message;
                return;
            }

            RefreshState();
        }

        private void OpenLogsFolder()
        {
            var directory = string.IsNullOrWhiteSpace(_options.TranscriptsDirectory)
                ? _store.TranscriptsDirectory
                : _options.TranscriptsDirectory;

            try
            {
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _statusLabel.ForeColor = Theme.AccentRed;
                _statusLabel.Text = ex.Message;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Leaving a download running with nowhere to report would strand the file.
            _downloadCancellation?.Cancel();
            base.OnFormClosing(e);
        }
    }
}
