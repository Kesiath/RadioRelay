using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RadioRelay.Client.Api;
using RadioRelay.Client.AudioEngineNs;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Client.Input;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;
using RadioRelay.Client.UI;
using RadioRelay.Shared.Diagnostics;
using RadioRelay.Shared.Protocol;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace RadioRelay.Client
{
    /// <summary>
    /// Exposes the running client to the WebSocket control API.
    /// </summary>
    /// <remarks>
    /// Every change is pushed through the same controls a person would use, so an
    /// API call and a mouse click take identical paths and cannot drift apart.
    /// The UI control lock deliberately does not gate these calls: it guards
    /// against accidental clicks during gameplay, which is exactly when a
    /// controlling program is expected to be driving the radios.
    /// </remarks>
    public partial class MainForm : IRadioControlSurface
    {
        /// <summary>How long a burst of API changes settles before settings are written.</summary>
        private const int SettingsSaveDelayMs = 1000;

        private ControlApiServer? _controlApi;
        private ControlApiOptions _controlApiOptions = new();
        private WinFormsTimer? _controlApiSaveTimer;
        private string[] _commandLineWarnings = Array.Empty<string>();
        private bool _controlApiStopping;

        /// <summary>Radios the API is currently keying, kept apart from hardware PTT.</summary>
        private readonly HashSet<RadioChannel> _apiTransmittingChannels = new();

        private string _connectionStatus = "disconnected";
        private PresenceChannelCount[] _lastPresenceCounts = Array.Empty<PresenceChannelCount>();
        private int _lastTotalUserCount;

        // Lifecycle.

        /// <summary>
        /// Names any command-line argument that was not understood, so a mistyped
        /// switch does not look like a silently ignored setting.
        /// </summary>
        private void ReportCommandLineWarnings()
        {
            foreach (var argument in _commandLineWarnings)
                LogSafe($"Ignoring unrecognised command-line argument '{argument}'.");
        }

        private void StartControlApi()
        {
            if (_controlApi != null || !_controlApiOptions.Enabled) return;

            var validation = _controlApiOptions.Validate();
            if (!validation.IsValid)
            {
                LogSafe($"Control API not started: {validation.Error}");
                return;
            }

            try
            {
                var server = new ControlApiServer(this, _controlApiOptions, LogSafe, ClientDiagnostics.Current);
                server.Start();
                _controlApi = server;

                LogSafe(server.RequiresToken
                    ? $"Control API listening on {server.Endpoint} (token required)."
                    : $"Control API listening on {server.Endpoint}.");
                if (!validation.IsLoopback)
                    LogSafe("Control API is reachable from the network; keep its token secret.");
            }
            catch (Exception ex)
            {
                _controlApi = null;
                LogSafe($"Control API failed to start: {ex.Message}");
                ClientDiagnostics.Current?.LogException(
                    ErrorCodes.ClientControlApiFailure,
                    "control API failed to start",
                    ex);
            }
        }

        private void StopControlApi()
        {
            _controlApiStopping = true;
            var server = _controlApi;
            _controlApi = null;
            server?.Dispose();

            // Any pending save is covered by the one that shutdown performs.
            _controlApiSaveTimer?.Stop();
            _controlApiSaveTimer?.Dispose();
            _controlApiSaveTimer = null;
        }

        /// <summary>
        /// Coalesces settings writes made on behalf of the API. A hardware knob or a
        /// game script can send changes far faster than a disk write should follow
        /// them, so the write trails the last change rather than every one.
        /// </summary>
        private void RequestControlApiSettingsSave()
        {
            if (_controlApiSaveTimer == null)
            {
                _controlApiSaveTimer = new WinFormsTimer { Interval = SettingsSaveDelayMs };
                _controlApiSaveTimer.Tick += (_, _) =>
                {
                    _controlApiSaveTimer?.Stop();
                    SaveCurrentSettings();
                };
            }

            _controlApiSaveTimer.Stop();
            _controlApiSaveTimer.Start();
        }

        // Event publishing. Each is a no-op while the API is switched off.

        private void PublishControlApiRadios() => _controlApi?.PublishRadios(BuildRadioSnapshots());

        private void PublishControlApiActivity(RadioChannel channel)
        {
            var server = _controlApi;
            if (server == null) return;

            var row = _radioRows.Find(candidate => ReferenceEquals(candidate.Channel, channel));
            if (row == null) return;

            var index = _radioRows.IndexOf(row);
            var activity = CurrentActivity(row);
            server.PublishActivity(new RadioActivitySnapshot
            {
                Index = index,
                Name = channel.Name,
                DisplayName = channel.DisplayName,
                Activity = activity,
                Transmitting = activity == "transmitting",
                Receiving = activity == "receiving",
                PoweredOn = channel.IsPoweredOn
            });
            server.PublishRadios(BuildRadioSnapshots());
        }

        private void PublishControlApiConnection() => _controlApi?.PublishConnection(BuildConnectionSnapshot());

        /// <summary>Last announced transcription state, so identical events are not resent.</summary>
        private string _lastPublishedTranscription = "";

        /// <summary>
        /// Announces subtitle and comms-recorder state. Called from the same places that
        /// update the two toolbar buttons, so the API never disagrees with the UI.
        /// <para>
        /// Switching subtitles off touches both buttons and so reaches this twice;
        /// de-duplicating here keeps that an implementation detail rather than
        /// something every call site has to be careful about. Mirrors the identical-JSON
        /// check the server already applies to radio state.
        /// </para>
        /// </summary>
        private void PublishControlApiTranscription()
        {
            var server = _controlApi;
            if (server == null) return;

            var snapshot = BuildTranscriptionSnapshot();
            var json = ControlApiJson.Serialize(snapshot);
            if (json == _lastPublishedTranscription) return;

            _lastPublishedTranscription = json;
            server.PublishTranscription(snapshot);
        }

        private TranscriptionSnapshot BuildTranscriptionSnapshot()
        {
            var options = _settings.Transcription ?? new TranscriptionOptions();
            var tier = WhisperModelCatalog.Resolve(options.Model);

            return new TranscriptionSnapshot
            {
                SubtitlesEnabled = _transcription != null,
                SubtitlesStarting = _subtitlesStarting,
                ModelInstalled = _modelStore.IsInstalled(tier),
                Model = tier.Id,
                ModelDisplayName = tier.DisplayName,
                TranscribeReceive = options.TranscribeReceive,
                TranscribeTransmit = options.TranscribeTransmit,
                Recording = _commsRecorder != null,
                RecordingPath = _commsRecorder?.FilePath,
                RecordedTransmissions = _commsRecorder?.TransmissionCount ?? 0
            };
        }

        /// <summary>
        /// Records the connection state the status label is showing and tells any
        /// controlling program about it.
        /// </summary>
        private void SetConnectionStatus(string status)
        {
            if (_connectionStatus == status) return;
            _connectionStatus = status;
            PublishControlApiConnection();
        }

        private void PublishControlApiPresence()
        {
            var server = _controlApi;
            if (server == null) return;

            server.PublishPresence(new PresenceSnapshot
            {
                TotalUsers = _lastTotalUserCount,
                Radios = _radioRows.Select((row, index) => new PresenceRadioSnapshot
                {
                    Index = index,
                    Name = row.Channel.Name,
                    Frequency = row.Channel.Frequency,
                    UserCount = row.UserCount,
                    Members = MembersFor(row.Channel)
                }).ToArray()
            });
            server.PublishRadios(BuildRadioSnapshots());
        }

        private void PublishControlApiLog(string message) => _controlApi?.PublishLog(message);

        private string[] MembersFor(RadioChannel channel)
        {
            foreach (var count in _lastPresenceCounts)
            {
                if (count.Matches(channel.Frequency, channel.SelectedNet.NetIdHash))
                    return count.ClientNames ?? Array.Empty<string>();
            }
            return Array.Empty<string>();
        }

        // Snapshot building. All of these run on the UI thread.

        private RadioSnapshot[] BuildRadioSnapshots() =>
            _radioRows.Select((row, index) => BuildRadioSnapshot(row, index)).ToArray();

        private RadioSnapshot BuildRadioSnapshot(RadioRow row) =>
            BuildRadioSnapshot(row, _radioRows.IndexOf(row));

        private RadioSnapshot BuildRadioSnapshot(RadioRow row, int index)
        {
            var channel = row.Channel;
            var activity = CurrentActivity(row);

            return new RadioSnapshot
            {
                Index = index,
                Name = channel.Name,
                DisplayName = channel.DisplayName,
                LocalName = channel.LocalName,
                Frequency = channel.Frequency,
                DefaultFrequency = channel.DefaultFrequency,
                Channel = channel.SelectedChannel,
                ChannelName = channel.SelectedChannelName,
                Passcode = channel.Passcode,
                Encrypted = !channel.SelectedNet.IsUnencrypted,
                PoweredOn = channel.IsPoweredOn,
                VolumePercent = row.Vol.Value,
                Volume = row.Vol.Value / 100f,
                Ear = ControlApiParameters.FormatEar(channel.Ear),
                HudColor = ControlApiParameters.FormatHudColor(channel.HudColor.ToArgb()),
                IsIntercom = channel.IsIntercom,
                UserCount = row.UserCount,
                Activity = activity,
                Transmitting = activity == "transmitting",
                PttPrimary = _pttInput.GetBinding(channel, PttSlot.Primary)?.DisplayName ?? "",
                PttSecondary = _pttInput.GetBinding(channel, PttSlot.Secondary)?.DisplayName ?? "",
                Presets = channel.GetPresetSnapshot().Select(preset => new PresetSnapshot
                {
                    Channel = preset.Channel,
                    Name = preset.Name,
                    Frequency = preset.Frequency,
                    Passcode = preset.Passcode,
                    Encrypted = !string.IsNullOrWhiteSpace(preset.Passcode)
                }).ToArray()
            };
        }

        private string CurrentActivity(RadioRow row)
        {
            if (!row.Channel.IsPoweredOn) return "idle";
            return _activityTracker.GetActivity(row.Channel) switch
            {
                RadioActivityKind.Transmitting => "transmitting",
                RadioActivityKind.Receiving => "receiving",
                _ => "idle"
            };
        }

        private ConnectionSnapshot BuildConnectionSnapshot() => new()
        {
            Status = _connectionStatus,
            Connected = _connectionStatus == "connected",
            Host = _serverBox.Text,
            Port = (int)_portBox.Value,
            Callsign = _callsignBox.Text,
            HasPassword = _serverPasswordBox.Text.Length > 0,
            TotalUsers = _lastTotalUserCount
        };

        private AudioSnapshot BuildAudioSnapshot() => new()
        {
            InputDeviceIndex = _inputDeviceBox.SelectedItem is DeviceItem input ? input.Index : -1,
            InputDeviceName = _inputDeviceBox.SelectedItem?.ToString() ?? "",
            OutputDeviceIndex = _outputDeviceBox.SelectedItem is DeviceItem output ? output.Index : -1,
            OutputDeviceName = _outputDeviceBox.SelectedItem?.ToString() ?? "",
            PassthroughDeviceId = _passthroughDeviceBox.SelectedItem is EndpointItem endpoint ? endpoint.Id : null,
            PassthroughDeviceName = _passthroughDeviceBox.SelectedItem?.ToString() ?? "",
            InputGain = _inputGainSlider.Value / 100f,
            InputClickVolume = _inputClickVolSlider.Value / 100f,
            OutputClickVolume = _outputClickVolSlider.Value / 100f,
            TalkOverWarningVolume = _talkOverVolSlider.Value / 100f,
            PassthroughVolume = _passthroughVolumeSlider.Value / 100f,
            ApplicationAmbienceGain = _applicationAmbienceGainSlider.Value / 100f,
            MicTestActive = _audioEngine?.IsMicTestActive == true
        };

        private AppSnapshot BuildAppSnapshot() => new()
        {
            Version = ApplicationVersion.Current,
            ControlLocked = _controlLockEnabled,
            StatusBarVisible = _statusOverlay.OverlayEnabled,
            HudEditMode = _hudEditMode,
            PttReleaseDelayMs = _pttReleaseDelayMs,
            RadioCount = _radioRows.Count
        };

        // IRadioControlSurface.

        public ControlApiSnapshot GetSnapshot() => RunOnUi(() => new ControlApiSnapshot
        {
            App = BuildAppSnapshot(),
            Connection = BuildConnectionSnapshot(),
            Audio = BuildAudioSnapshot(),
            Transcription = BuildTranscriptionSnapshot(),
            Radios = BuildRadioSnapshots()
        });

        public RadioSnapshot[] GetRadios() => RunOnUi(BuildRadioSnapshots);

        public RadioSnapshot GetRadio(int radioIndex) => RunOnUi(() => BuildRadioSnapshot(RequireRow(radioIndex)));

        public RadioSnapshot ApplyRadioUpdate(int radioIndex, RadioUpdate update) => RunOnUi(() =>
        {
            var row = RequireRow(radioIndex);

            // Channel first: selecting a preset loads its frequency and passcode,
            // which any explicit tuning in the same call is meant to override.
            if (update.Channel.HasValue)
            {
                var channelNumber = RequireChannelNumber(update.Channel.Value);
                if (row.Channel.SelectedChannel != channelNumber)
                    ApplyRadioChannelSelection(row, channelNumber);
            }

            if (update.Name != null) row.NameBox.Text = update.Name;
            if (update.ChannelName != null) row.ChannelNameBox.Text = update.ChannelName;
            if (update.Frequency.HasValue) row.Freq.Value = RequireFrequency(update.Frequency.Value);
            if (update.Passcode != null) row.Passcode.Text = update.Passcode;
            if (update.VolumePercent.HasValue) row.Vol.Value = RequireVolumePercent(row, update.VolumePercent.Value);
            if (update.Ear.HasValue) row.Ear.SelectedItem = update.Ear.Value;
            if (update.HudColorArgb.HasValue) ApplyHudColor(row, Color.FromArgb(update.HudColorArgb.Value));

            if (update.TogglePower == true) SetRadioPower(row, !row.Channel.IsPoweredOn);
            else if (update.PoweredOn.HasValue) SetRadioPower(row, update.PoweredOn.Value);

            RequestControlApiSettingsSave();
            PublishControlApiRadios();
            return BuildRadioSnapshot(row);
        });

        public RadioSnapshot AdjustRadioVolume(int radioIndex, int deltaPercent) => RunOnUi(() =>
        {
            var row = RequireRow(radioIndex);
            row.Vol.Value = Math.Clamp(row.Vol.Value + deltaPercent, row.Vol.Minimum, row.Vol.Maximum);
            RequestControlApiSettingsSave();
            PublishControlApiRadios();
            return BuildRadioSnapshot(row);
        });

        public RadioSnapshot SetRadioPreset(int radioIndex, int channel, RadioPresetUpdate update) => RunOnUi(() =>
        {
            var row = RequireRow(radioIndex);
            var channelNumber = RequireChannelNumber(channel);
            var frequency = update.Frequency.HasValue ? (float?)RequireFrequency(update.Frequency.Value) : null;

            row.Channel.ConfigurePreset(channelNumber, update.Name, frequency, update.Passcode);
            RefreshChannelSelector(row);

            // Editing the tuned preset moves the radio, so mirror it onto the card.
            if (row.Channel.SelectedChannel == channelNumber)
            {
                row.ApplyingPreset = true;
                try
                {
                    row.ChannelNameBox.Text = row.Channel.SelectedChannelName;
                    row.Freq.Value = (decimal)Math.Clamp(
                        row.Channel.Frequency,
                        (float)row.Freq.Minimum,
                        (float)row.Freq.Maximum);
                    row.Passcode.Text = row.Channel.Passcode;
                    UpdateEncryptState(row);
                }
                finally
                {
                    row.ApplyingPreset = false;
                }

                ResubscribeIfConnected();
                _audioEngine?.OnChannelTuningChanged(row.Channel);
                _statusOverlay.RefreshContent();
            }

            _icpOverlay.RefreshChannelNames();
            RequestControlApiSettingsSave();
            PublishControlApiRadios();
            return BuildRadioSnapshot(row);
        });

        public RadioSnapshot SetRadioTransmit(int radioIndex, bool transmit) => RunOnUi(() =>
        {
            var row = RequireRow(radioIndex);

            if (transmit)
            {
                if (!row.Channel.IsPoweredOn)
                    throw ControlApiException.Failed($"{row.Channel.DisplayName} is switched off.");

                if (_apiTransmittingChannels.Add(row.Channel))
                    OnPttDown(row.Channel);
            }
            // Only release what the API keyed, so it cannot cut a held hardware PTT.
            else if (_apiTransmittingChannels.Remove(row.Channel))
            {
                OnPttUp(row.Channel);
            }

            return BuildRadioSnapshot(row);
        });

        public ConnectionSnapshot GetConnection() => RunOnUi(BuildConnectionSnapshot);

        public ConnectionSnapshot ApplyConnectionUpdate(ConnectionUpdate update) => RunOnUi(() =>
        {
            if (update.Host != null) _serverBox.Text = update.Host.Trim();
            if (update.Port.HasValue)
            {
                if (update.Port.Value < (int)_portBox.Minimum || update.Port.Value > (int)_portBox.Maximum)
                {
                    throw ControlApiException.InvalidParams(
                        $"Port must be {_portBox.Minimum}-{_portBox.Maximum}.");
                }
                _portBox.Value = update.Port.Value;
            }
            if (update.Password != null) _serverPasswordBox.Text = update.Password;
            if (update.Callsign != null) _callsignBox.Text = update.Callsign;

            ResubscribeIfConnected();
            RequestControlApiSettingsSave();
            PublishControlApiConnection();
            return BuildConnectionSnapshot();
        });

        public ConnectionSnapshot SetConnected(bool connected) => RunOnUi(() =>
        {
            var isConnected = _relayClient?.IsConnected == true;
            if (isConnected != connected) ToggleConnection();
            PublishControlApiConnection();
            return BuildConnectionSnapshot();
        });

        public AudioSnapshot GetAudio() => RunOnUi(BuildAudioSnapshot);

        public AudioDevicesSnapshot GetAudioDevices() => RunOnUi(() => new AudioDevicesSnapshot
        {
            Inputs = AudioDeviceEnumerator.GetInputDevices()
                .Select(device => new AudioDeviceSnapshot { Index = device.Index, Name = device.Name })
                .ToArray(),
            Outputs = AudioDeviceEnumerator.GetOutputDevices()
                .Select(device => new AudioDeviceSnapshot { Index = device.Index, Name = device.Name })
                .ToArray(),
            PassthroughEndpoints = AudioDeviceEnumerator.GetOutputEndpoints()
                .Select(endpoint => new AudioEndpointSnapshot { Id = endpoint.Id, Name = endpoint.Name })
                .ToArray()
        });

        public AudioSnapshot ApplyAudioUpdate(AudioUpdate update) => RunOnUi(() =>
        {
            if (update.InputDeviceIndex.HasValue)
                SelectDeviceOrThrow(_inputDeviceBox, update.InputDeviceIndex.Value, "input");
            if (update.OutputDeviceIndex.HasValue)
                SelectDeviceOrThrow(_outputDeviceBox, update.OutputDeviceIndex.Value, "output");

            if (update.InputGain.HasValue)
                _inputGainSlider.Value = GainToSlider(_inputGainSlider, update.InputGain.Value, "inputGain");
            if (update.InputClickVolume.HasValue)
                _inputClickVolSlider.Value = GainToSlider(_inputClickVolSlider, update.InputClickVolume.Value, "inputClickVolume");
            if (update.OutputClickVolume.HasValue)
                _outputClickVolSlider.Value = GainToSlider(_outputClickVolSlider, update.OutputClickVolume.Value, "outputClickVolume");
            if (update.TalkOverWarningVolume.HasValue)
                _talkOverVolSlider.Value = GainToSlider(_talkOverVolSlider, update.TalkOverWarningVolume.Value, "talkOverWarningVolume");
            if (update.PassthroughVolume.HasValue)
                _passthroughVolumeSlider.Value = GainToSlider(_passthroughVolumeSlider, update.PassthroughVolume.Value, "passthroughVolume");
            if (update.ApplicationAmbienceGain.HasValue)
                _applicationAmbienceGainSlider.Value = GainToSlider(_applicationAmbienceGainSlider, update.ApplicationAmbienceGain.Value, "applicationAmbienceGain");

            if (update.MicTestActive.HasValue) SetMicTestActive(update.MicTestActive.Value);

            RequestControlApiSettingsSave();
            return BuildAudioSnapshot();
        });

        public AppSnapshot GetApp() => RunOnUi(BuildAppSnapshot);

        public TranscriptionSnapshot GetTranscription() => RunOnUi(BuildTranscriptionSnapshot);

        public AppSnapshot ApplyAppUpdate(AppUpdate update) => RunOnUi(() =>
        {
            if (update.ControlLocked.HasValue && update.ControlLocked.Value != _controlLockEnabled)
            {
                _controlLockEnabled = update.ControlLocked.Value;
                ApplyControlLock();
            }

            if (update.StatusBarVisible.HasValue) SetStatusBarEnabled(update.StatusBarVisible.Value);

            if (update.PttReleaseDelayMs.HasValue)
            {
                var delay = update.PttReleaseDelayMs.Value;
                if (delay < (int)_pttReleaseDelayBox.Minimum || delay > (int)_pttReleaseDelayBox.Maximum)
                {
                    throw ControlApiException.InvalidParams(
                        $"pttReleaseDelayMs must be {_pttReleaseDelayBox.Minimum}-{_pttReleaseDelayBox.Maximum}.");
                }
                _pttReleaseDelayBox.Value = delay;
            }

            RequestControlApiSettingsSave();
            return BuildAppSnapshot();
        });

        public void SaveSettings() => RunOnUi(() =>
        {
            SaveCurrentSettings();
            return true;
        });

        // Helpers.

        /// <summary>
        /// Runs the change on the UI thread, because every control the API touches
        /// belongs to it.
        /// </summary>
        private T RunOnUi<T>(Func<T> action)
        {
            if (_controlApiStopping || IsDisposed || Disposing)
                throw ControlApiException.Unavailable("The client is shutting down.");

            if (!InvokeRequired) return action();

            if (!IsHandleCreated)
                throw ControlApiException.Unavailable("The client is still starting up.");

            try
            {
                return Invoke(action);
            }
            catch (ObjectDisposedException)
            {
                throw ControlApiException.Unavailable("The client is shutting down.");
            }
            catch (InvalidOperationException)
            {
                throw ControlApiException.Unavailable("The client is not ready for control commands.");
            }
        }

        private RadioRow RequireRow(int radioIndex)
        {
            var row = RadioRowAt(radioIndex);
            if (row != null) return row;

            throw ControlApiException.InvalidParams(
                $"No radio at index {radioIndex}; this client has {_radioRows.Count} radios (0-{_radioRows.Count - 1}).");
        }

        private static int RequireChannelNumber(int channel)
        {
            if (channel < 1 || channel > RadioChannel.PresetCount)
                throw ControlApiException.InvalidParams($"Channel must be 1-{RadioChannel.PresetCount}.");
            return channel;
        }

        private decimal RequireFrequency(float frequency)
        {
            var minimum = _radioRows.Count > 0 ? _radioRows[0].Freq.Minimum : 2m;
            var maximum = _radioRows.Count > 0 ? _radioRows[0].Freq.Maximum : 999m;
            var value = (decimal)frequency;

            if (value < minimum || value > maximum)
                throw ControlApiException.InvalidParams($"Frequency must be {minimum}-{maximum} MHz.");

            // The field carries three decimals; round rather than silently truncate.
            return Math.Round(value, 3);
        }

        private static int RequireVolumePercent(RadioRow row, int volumePercent)
        {
            if (volumePercent < row.Vol.Minimum || volumePercent > row.Vol.Maximum)
            {
                throw ControlApiException.InvalidParams(
                    $"Volume must be {row.Vol.Minimum}-{row.Vol.Maximum} percent.");
            }
            return volumePercent;
        }

        private static int GainToSlider(ModernSlider slider, float gain, string field)
        {
            var value = (int)Math.Round(gain * 100f);
            if (value < slider.Minimum || value > slider.Maximum)
            {
                throw ControlApiException.InvalidParams(
                    $"{field} must be {slider.Minimum / 100f}-{slider.Maximum / 100f}.");
            }
            return value;
        }

        private static void SelectDeviceOrThrow(DarkComboBox box, int deviceIndex, string role)
        {
            foreach (var item in box.Items)
            {
                if (item is not DeviceItem device || device.Index != deviceIndex) continue;
                box.SelectedItem = device;
                return;
            }

            throw ControlApiException.InvalidParams($"No {role} device with index {deviceIndex}.");
        }

        private void ApplyHudColor(RadioRow row, Color color)
        {
            row.Channel.HudColor = color;
            row.ColorButton.BackColor = color;
            _statusOverlay.RefreshContent();
        }
    }
}
