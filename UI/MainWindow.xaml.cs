using BtAudioMixer.Core;
using BtAudioMixer.Core.Bluetooth;
using BtAudioMixer.Core.Devices;
using BtAudioMixer.Core.Diagnostics;
using BtAudioMixer.Core.Mixing;
using BtAudioMixer.Core.Platform;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Windows.Media.Audio;

namespace BtAudioMixer.UI
{
    public partial class MainWindow : Window
    {
        private sealed record BtDeviceItem(string Id, string Name);

        private enum HotKeyAction
        {
            MutePhone = 1,
            MuteSystem = 2,
            StartMixer = 3
        }

        private readonly FileAppLogger _logger = new();
        private readonly AudioDeviceRepository _deviceRepository;
        private readonly MmcssThreadBooster _threadBooster;
        private readonly LatencyTelemetry _telemetry;
        private readonly AudioPlaybackConnectionManager _btManager;
        private readonly MixerEngine _mixer;
        private readonly AppConfiguration _config;
        private readonly System.Windows.Forms.NotifyIcon _notifyIcon;
        private readonly System.Windows.Forms.ToolStripMenuItem _trayToggleMixItem;
        private readonly ObservableCollection<LogEntry> _logEntries = new();
        private bool _isExiting;
        private bool _suppressAutoSwitchEvents;
        private string? _originalDefaultDeviceId;
        private bool _isPhoneMuted;
        private bool _isSystemMuted;
        private GlobalHotKeyManager? _hotKeyManager;
        private HotKeyAction? _pendingHotKeyCapture;
        private readonly DispatcherTimer _meterTimer;
        private bool _isTestToneOnPhonePlaying;
        private bool _isTestToneOnSystemPlaying;
        private bool _phoneWasOpened;

        public MainWindow()
        {
            InitializeComponent();

            LogListBox.ItemsSource = _logEntries;

            _config = AppConfiguration.Load(_logger);
            HealPendingDefaultDeviceRestore();
            _deviceRepository = new AudioDeviceRepository(_logger);
            _threadBooster = new MmcssThreadBooster(_logger);
            _telemetry = new LatencyTelemetry(_logger);
            _btManager = new AudioPlaybackConnectionManager(_logger);
            _btManager.StateChanged += (_, state) => Dispatcher.Invoke(() => OnPhoneStateChanged(state));
            _mixer = new MixerEngine(_telemetry, _threadBooster, _logger);
            UpdatePhoneStatusDisplay();

            PhoneVolumeSlider.Value = _config.PhoneVolume;
            SystemVolumeSlider.Value = _config.SystemVolume;
            MutePhoneHotKeyBox.Text = _config.MutePhoneHotKey ?? "(none)";
            MuteSystemHotKeyBox.Text = _config.MuteSystemHotKey ?? "(none)";
            StartMixerHotKeyBox.Text = _config.StartMixerHotKey ?? "(none)";

            (_notifyIcon, _trayToggleMixItem) = CreateTrayIcon();

            SystemEvents.SessionEnding += (_, _) => RestoreOriginalDefaultDevice();

            _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _meterTimer.Tick += MeterTimer_Tick;

            PreviewKeyDown += Window_PreviewKeyDown;

            Loaded += async (_, _) =>
            {
                await RefreshAllDevicesAsync();
                ApplySavedAutoSwitchSetting();
                InitializeHotKeys();
            };
            Closing += MainWindow_Closing;
            StateChanged += MainWindow_StateChanged;
        }

        private (System.Windows.Forms.NotifyIcon, System.Windows.Forms.ToolStripMenuItem) CreateTrayIcon()
        {
            var notifyIcon = new System.Windows.Forms.NotifyIcon
            {
                Text = "Bluetooth Audio Mixer",
                Icon = System.Drawing.SystemIcons.Application,
                Visible = true
            };

            notifyIcon.DoubleClick += (_, _) => ShowWindow();

            var contextMenu = new System.Windows.Forms.ContextMenuStrip();
            contextMenu.Items.Add("Show", null, (_, _) => ShowWindow());
            contextMenu.Items.Add("-");
            var toggleMixItem = new System.Windows.Forms.ToolStripMenuItem("Start Mixing");
            toggleMixItem.Click += (_, _) => StartStopButton_Click(this, new RoutedEventArgs());
            contextMenu.Items.Add(toggleMixItem);
            contextMenu.Items.Add("-");
            contextMenu.Items.Add("Exit", null, (_, _) =>
            {
                _isExiting = true;
                Close();
            });
            notifyIcon.ContextMenuStrip = contextMenu;

            return (notifyIcon, toggleMixItem);
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (_isExiting)
            {
                OnClosing();
                return;
            }

            e.Cancel = true;
            Hide();
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized)
            {
                Hide();
            }
        }

        private void ShowWindow()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e) => await RefreshAllDevicesAsync();

        private async System.Threading.Tasks.Task RefreshAllDevicesAsync()
        {
            var renderDevices = _deviceRepository.GetRenderDevices();

            PhoneSourceCombo.ItemsSource = renderDevices;
            SystemSourceCombo.ItemsSource = renderDevices;
            OutputCombo.ItemsSource = renderDevices;

            SelectById(PhoneSourceCombo, renderDevices, _config.PhoneSourceDeviceId);
            SelectById(SystemSourceCombo, renderDevices, _config.SystemSourceDeviceId);
            SelectById(OutputCombo, renderDevices, _config.OutputDeviceId);

            ReportVirtualCableStatus(renderDevices);
            UpdateDeviceConflictWarning();

            try
            {
                var btDevices = await AudioPlaybackConnectionManager.ListCandidateDevicesAsync();
                var items = btDevices.Select(d => new BtDeviceItem(d.Id, d.Name)).ToList();
                PhoneDeviceCombo.ItemsSource = items;
                var match = items.FirstOrDefault(d => d.Id == _config.PhoneBluetoothDeviceId);
                if (match is not null)
                {
                    PhoneDeviceCombo.SelectedItem = match;
                }
            }
            catch (Exception ex)
            {
                Log($"Could not enumerate Bluetooth devices: {ex.Message}", LogLevel.Warning);
            }
        }

        private void ReportVirtualCableStatus(List<AudioDevice> renderDevices)
        {
            var cables = VirtualCableDetector.FindVirtualCables(renderDevices);

            if (cables.Count > 0)
            {
                AutoAssignCables(cables);
            }

            if (cables.Count == 0)
            {
                Log("No virtual audio cable detected. You'll need one so the phone's audio has a silent device to land on " +
                    "instead of playing out loud — get VB-CABLE free from vb-audio.com/Cable, or Virtual Audio Cable from ntonyx.com.",
                    LogLevel.Warning);
            }
            else if (cables.Count == 1)
            {
                Log($"One virtual cable detected ({cables[0].Name}) — enough for the phone source. For system audio too " +
                    "(so you don't hear it twice, once from real speakers and once in the mix), add a second cable: " +
                    "VB-CABLE's free A+B pack, or a second line via your existing cable's control panel if it supports one.");
            }
            else
            {
                Log($"{cables.Count} virtual cables detected ({string.Join(", ", cables.Select(c => c.Name))}) — enough for both sources.");
            }
        }

        private void AutoAssignCables(List<AudioDevice> cables)
        {
            if (string.IsNullOrEmpty(_config.PhoneSourceDeviceId))
            {
                PhoneSourceCombo.SelectedItem = cables[0];
                _config.PhoneSourceDeviceId = cables[0].Id;
                Log($"Auto-selected '{cables[0].Name}' for 'Phone lands on'.");
            }

            if (string.IsNullOrEmpty(_config.SystemSourceDeviceId) && cables.Count > 1)
            {
                var systemCable = cables.First(c => c.Id != (PhoneSourceCombo.SelectedItem as AudioDevice)?.Id);
                SystemSourceCombo.SelectedItem = systemCable;
                _config.SystemSourceDeviceId = systemCable.Id;
                Log($"Auto-selected '{systemCable.Name}' for 'System audio device'.");
            }
        }

        private void ApplySavedAutoSwitchSetting()
        {
            _suppressAutoSwitchEvents = true;
            AutoSwitchDefaultDeviceCheckBox.IsChecked = _config.AutoSwitchDefaultDevice;
            _suppressAutoSwitchEvents = false;
        }

        private void PhoneSourceCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_mixer.IsRunning && AutoSwitchDefaultDeviceCheckBox.IsChecked == true && PhoneSourceCombo.SelectedItem is AudioDevice phoneSource)
            {
                TrySwitchDefaultDevice(phoneSource);
            }

            UpdateDeviceConflictWarning();
        }

        private void SystemSourceCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateDeviceConflictWarning();

        private void OutputCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateDeviceConflictWarning();

        private void UpdateDeviceConflictWarning()
        {
            var phone = PhoneSourceCombo.SelectedItem as AudioDevice;
            var system = SystemSourceCombo.SelectedItem as AudioDevice;
            var output = OutputCombo.SelectedItem as AudioDevice;

            string? warning = null;
            if (phone is not null && phone.Id == output?.Id)
            {
                warning = "'Phone lands on' and 'Output' are the same device — loopback-capturing a device you're also rendering to will fail or conflict. Pick your real earbuds for Output.";
            }
            else if (system is not null && system.Id == output?.Id)
            {
                warning = "'System audio device' and 'Output' are the same device — loopback-capturing a device you're also rendering to will fail or conflict. Pick your real earbuds for Output.";
            }
            else if (phone is not null && phone.Id == system?.Id)
            {
                warning = "'Phone lands on' and 'System audio device' are the same device — both channels will capture the same audio instead of being separated. Use two different virtual cables.";
            }

            DeviceConflictWarningText.Text = warning ?? string.Empty;
            DeviceConflictWarningText.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AutoSwitchDefaultDeviceCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressAutoSwitchEvents)
            {
                return;
            }

            if (PhoneSourceCombo.SelectedItem is not AudioDevice phoneSource)
            {
                Log("Select a 'Phone lands on' device first.");
                AutoSwitchDefaultDeviceCheckBox.IsChecked = false;
                return;
            }

            var result = System.Windows.MessageBox.Show(
                $"While mixing is running, this will change your Windows default playback device to '{phoneSource.Name}', " +
                "and restore your previous default the moment you stop mixing.\n\nContinue?",
                "Change Windows Default Playback Device",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
            {
                AutoSwitchDefaultDeviceCheckBox.IsChecked = false;
                return;
            }

            _config.AutoSwitchDefaultDevice = true;

            if (_mixer.IsRunning)
            {
                TrySwitchDefaultDevice(phoneSource);
            }
        }

        private void AutoSwitchDefaultDeviceCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressAutoSwitchEvents)
            {
                return;
            }

            _config.AutoSwitchDefaultDevice = false;
            RestoreOriginalDefaultDevice();
        }

        private void TrySwitchDefaultDevice(AudioDevice device)
        {
            try
            {
                if (_originalDefaultDeviceId is null)
                {
                    _originalDefaultDeviceId = _deviceRepository.GetDefaultDeviceId();
                    _config.PendingDefaultDeviceRestoreId = _originalDefaultDeviceId;
                    _config.Save(_logger);
                }

                if (_originalDefaultDeviceId == device.Id)
                {
                    return;
                }

                DefaultAudioDeviceSwitcher.SetDefaultDevice(device.Id);
                Log($"Windows default playback device switched to '{device.Name}'.");
            }
            catch (Exception ex)
            {
                Log($"Could not switch the Windows default playback device: {ex.Message}", LogLevel.Warning);
            }
        }

        private void RestoreOriginalDefaultDevice()
        {
            if (_originalDefaultDeviceId is null)
            {
                return;
            }

            try
            {
                DefaultAudioDeviceSwitcher.SetDefaultDevice(_originalDefaultDeviceId);
                Log("Restored your previous Windows default playback device.");
            }
            catch (Exception ex)
            {
                Log($"Could not restore the previous default playback device: {ex.Message}", LogLevel.Warning);
            }
            finally
            {
                _originalDefaultDeviceId = null;
                _config.PendingDefaultDeviceRestoreId = null;
                _config.Save(_logger);
            }
        }

        private void HealPendingDefaultDeviceRestore()
        {
            if (_config.PendingDefaultDeviceRestoreId is null)
            {
                return;
            }

            try
            {
                DefaultAudioDeviceSwitcher.SetDefaultDevice(_config.PendingDefaultDeviceRestoreId);
                Log("Restored the Windows default playback device left switched from a previous session that didn't close cleanly.");
            }
            catch (Exception ex)
            {
                Log($"Could not restore the leftover default playback device from a previous session: {ex.Message}", LogLevel.Warning);
            }
            finally
            {
                _config.PendingDefaultDeviceRestoreId = null;
                _config.Save(_logger);
            }
        }

        private static void SelectById(System.Windows.Controls.ComboBox combo, List<AudioDevice> devices, string? id)
        {
            var match = devices.FirstOrDefault(d => d.Id == id) ?? devices.FirstOrDefault(d => d.IsDefault);
            if (match is not null)
            {
                combo.SelectedItem = match;
            }
        }

        private async void ConnectPhoneButton_Click(object sender, RoutedEventArgs e)
        {
            if (PhoneDeviceCombo.SelectedItem is not BtDeviceItem device)
            {
                Log("Select a phone to connect first.");
                return;
            }

            try
            {
                _phoneWasOpened = false;
                await _btManager.ConnectAsync(device.Id);
                _config.PhoneBluetoothDeviceId = device.Id;
                UpdatePhoneStatusDisplay();
                Log($"Prepared connection to '{device.Name}'. Audio starts flowing once you click Start Mixing.");
            }
            catch (Exception ex)
            {
                Log($"Connect failed: {ex.Message}", LogLevel.Error);
            }
        }

        private void DisconnectPhoneButton_Click(object sender, RoutedEventArgs e)
        {
            if (_mixer.IsRunning)
            {
                StopMixing();
            }

            _phoneWasOpened = false;
            _btManager.Disconnect();
            UpdatePhoneStatusDisplay();
            Log("Phone disconnected.");
        }

        private void OnPhoneStateChanged(AudioPlaybackConnectionState state)
        {
            Log($"Phone connection state: {state}");

            if (state == AudioPlaybackConnectionState.Opened)
            {
                _phoneWasOpened = true;
            }
            else if (_phoneWasOpened)
            {
                HandleUnexpectedPhoneDisconnect();
            }

            UpdatePhoneStatusDisplay();
        }

        private void HandleUnexpectedPhoneDisconnect()
        {
            _phoneWasOpened = false;
            Log("Phone connection dropped unexpectedly — closing it on this side too.", LogLevel.Warning);

            if (_mixer.IsRunning)
            {
                StopMixing();
            }

            _btManager.Disconnect();
        }

        private void UpdatePhoneStatusDisplay()
        {
            if (!_btManager.IsConnected)
            {
                PhoneStatusDot.Fill = System.Windows.Media.Brushes.Red;
                PhoneStatusText.Text = "Not connected";
            }
            else if (_mixer.IsRunning)
            {
                PhoneStatusDot.Fill = System.Windows.Media.Brushes.LimeGreen;
                PhoneStatusText.Text = "Connected, mixing";
            }
            else
            {
                PhoneStatusDot.Fill = System.Windows.Media.Brushes.Orange;
                PhoneStatusText.Text = "Prepared, not mixing";
            }

            StartStopButton.IsEnabled = _btManager.IsConnected || _mixer.IsRunning;
        }

        private async void StartStopButton_Click(object sender, RoutedEventArgs e)
        {
            if (_mixer.IsRunning)
            {
                StopMixing();
                return;
            }

            if (!_btManager.IsConnected)
            {
                Log("Connect your phone before starting the mixer.");
                return;
            }

            if (PhoneSourceCombo.SelectedItem is not AudioDevice phoneSource ||
                SystemSourceCombo.SelectedItem is not AudioDevice systemSource ||
                OutputCombo.SelectedItem is not AudioDevice output)
            {
                Log("Select a phone-source device, system-source device, and output device first.");
                return;
            }

            try
            {
                if (_btManager.IsConnected)
                {
                    await _btManager.OpenAsync();
                }

                var phoneMmDevice = _deviceRepository.GetDevice(phoneSource.Id);
                var systemMmDevice = _deviceRepository.GetDevice(systemSource.Id);
                var outputMmDevice = _deviceRepository.GetDevice(output.Id);

                _mixer.Start(phoneMmDevice, systemMmDevice, outputMmDevice,
                    (float)PhoneVolumeSlider.Value, (float)SystemVolumeSlider.Value);

                _config.PhoneSourceDeviceId = phoneSource.Id;
                _config.SystemSourceDeviceId = systemSource.Id;
                _config.OutputDeviceId = output.Id;

                StartStopButton.Content = "Stop Mixing";
                _trayToggleMixItem.Text = "Stop Mixing";
                MixerStatusDot.Fill = System.Windows.Media.Brushes.LimeGreen;
                MixerStatusText.Text = "Running";
                SetAudioSourceControlsEnabled(false);
                UpdatePhoneStatusDisplay();
                ApplyPhoneVolume();
                ApplySystemVolume();
                _meterTimer.Start();

                if (_config.AutoSwitchDefaultDevice)
                {
                    TrySwitchDefaultDevice(phoneSource);
                }

                Log($"Mixing '{phoneSource.Name}' + '{systemSource.Name}' -> '{output.Name}'.");
            }
            catch (Exception ex)
            {
                Log($"Failed to start mixer: {ex.Message}", LogLevel.Error);
            }
        }

        private void StopMixing()
        {
            _mixer.Stop();
            StartStopButton.Content = "Start Mixing";
            _trayToggleMixItem.Text = "Start Mixing";
            MixerStatusDot.Fill = System.Windows.Media.Brushes.Gray;
            MixerStatusText.Text = "Stopped";
            SetAudioSourceControlsEnabled(true);
            _meterTimer.Stop();
            PhoneLevelMeter.Value = 0;
            SystemLevelMeter.Value = 0;

            if (_originalDefaultDeviceId is not null && _btManager.IsConnected)
            {
                _btManager.Disconnect();
                Log("Phone disconnected — AudioPlaybackConnection has no 'pause', so it has to be closed before the default device switches back, or its audio would leak straight to your restored default.");
            }

            UpdatePhoneStatusDisplay();
            RestoreOriginalDefaultDevice();
            Log("Mixer stopped.");
        }

        private void SetAudioSourceControlsEnabled(bool enabled)
        {
            PhoneSourceCombo.IsEnabled = enabled;
            SystemSourceCombo.IsEnabled = enabled;
            OutputCombo.IsEnabled = enabled;
            RefreshDevicesButton.IsEnabled = enabled;
        }

        private void PhoneVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _config.PhoneVolume = (float)e.NewValue;
            if (PhoneVolumeLabel is not null)
            {
                PhoneVolumeLabel.Text = $"{e.NewValue:P0}";
            }

            ApplyPhoneVolume();
        }

        private void SystemVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _config.SystemVolume = (float)e.NewValue;
            if (SystemVolumeLabel is not null)
            {
                SystemVolumeLabel.Text = $"{e.NewValue:P0}";
            }

            ApplySystemVolume();
        }

        private void ApplyPhoneVolume() => _mixer.PhoneVolume = _isPhoneMuted ? 0f : (float)PhoneVolumeSlider.Value;

        private void ApplySystemVolume() => _mixer.SystemVolume = _isSystemMuted ? 0f : (float)SystemVolumeSlider.Value;

        private void MutePhoneCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            _isPhoneMuted = MutePhoneCheckBox.IsChecked == true;
            ApplyPhoneVolume();
            Log(_isPhoneMuted ? "Phone muted." : "Phone unmuted.");
        }

        private void MuteSystemCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            _isSystemMuted = MuteSystemCheckBox.IsChecked == true;
            ApplySystemVolume();
            Log(_isSystemMuted ? "System audio muted." : "System audio unmuted.");
        }

        private void MeterTimer_Tick(object? sender, EventArgs e)
        {
            PhoneLevelMeter.Value = _mixer.PhonePeakLevel;
            SystemLevelMeter.Value = _mixer.SystemPeakLevel;

            if (_phoneWasOpened && _btManager.IsConnected && _btManager.CurrentState != AudioPlaybackConnectionState.Opened)
            {
                HandleUnexpectedPhoneDisconnect();
                UpdatePhoneStatusDisplay();
            }
        }

        private async void TestPhoneButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isTestToneOnPhonePlaying)
            {
                return;
            }

            await PlayTestToneAsync(PhoneSourceCombo.SelectedItem as AudioDevice, "phone-source", TestPhoneButton,
                v => _isTestToneOnPhonePlaying = v);
        }

        private async void TestSystemButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isTestToneOnSystemPlaying)
            {
                return;
            }

            await PlayTestToneAsync(SystemSourceCombo.SelectedItem as AudioDevice, "system-source", TestSystemButton,
                v => _isTestToneOnSystemPlaying = v);
        }

        private async System.Threading.Tasks.Task PlayTestToneAsync(AudioDevice? device, string label, System.Windows.Controls.Button button, Action<bool> setPlaying)
        {
            if (device is null)
            {
                Log($"Select a {label} device first.");
                return;
            }

            setPlaying(true);
            button.IsEnabled = false;
            try
            {
                var mmDevice = _deviceRepository.GetDevice(device.Id);
                var tone = new SignalGenerator(48000, 2) { Type = SignalGeneratorType.Sin, Frequency = 440, Gain = 0.2 };
                var limitedTone = new OffsetSampleProvider(tone) { Take = TimeSpan.FromSeconds(1.5) };
                using var player = new WasapiOut(mmDevice, AudioClientShareMode.Shared, useEventSync: false, latency: 100);
                player.Init(limitedTone.ToWaveProvider());
                player.Play();
                Log($"Playing a 1.5s test tone to '{device.Name}'" + (_mixer.IsRunning ? " — you should hear it through your output if this channel is wired correctly." : ".") );
                await System.Threading.Tasks.Task.Delay(1600);
                player.Stop();
            }
            catch (Exception ex)
            {
                Log($"Could not play a test tone to '{device.Name}': {ex.Message}", LogLevel.Warning);
            }
            finally
            {
                setPlaying(false);
                button.IsEnabled = true;
            }
        }

        private void InitializeHotKeys()
        {
            try
            {
                _hotKeyManager = new GlobalHotKeyManager(this);
                _hotKeyManager.HotKeyPressed += OnHotKeyPressed;

                RegisterConfiguredHotKey(HotKeyAction.MutePhone, _config.MutePhoneHotKey);
                RegisterConfiguredHotKey(HotKeyAction.MuteSystem, _config.MuteSystemHotKey);
                RegisterConfiguredHotKey(HotKeyAction.StartMixer, _config.StartMixerHotKey);
            }
            catch (Exception ex)
            {
                Log($"Could not set up keyboard shortcuts: {ex.Message}", LogLevel.Warning);
            }
        }

        private void RegisterConfiguredHotKey(HotKeyAction action, string? binding)
        {
            if (_hotKeyManager is null || !GlobalHotKeyManager.TryParse(binding, out var modifiers, out var key))
            {
                return;
            }

            if (!_hotKeyManager.Register((int)action, modifiers, key))
            {
                Log($"Could not register the '{action}' shortcut ({binding}) — it may already be in use by another app.", LogLevel.Warning);
            }
        }

        private void OnHotKeyPressed(int id)
        {
            switch ((HotKeyAction)id)
            {
                case HotKeyAction.MutePhone:
                    MutePhoneCheckBox.IsChecked = !(MutePhoneCheckBox.IsChecked == true);
                    break;
                case HotKeyAction.MuteSystem:
                    MuteSystemCheckBox.IsChecked = !(MuteSystemCheckBox.IsChecked == true);
                    break;
                case HotKeyAction.StartMixer:
                    if (StartStopButton.IsEnabled)
                    {
                        StartStopButton_Click(this, new RoutedEventArgs());
                    }
                    break;
            }
        }

        private void HotKeySetButton_Click(object sender, RoutedEventArgs e)
        {
            _pendingHotKeyCapture = GetActionForSetButton(sender);
            GetHotKeyTextBox(_pendingHotKeyCapture.Value).Text = "Press keys... (Esc to cancel)";
        }

        private void HotKeyClearButton_Click(object sender, RoutedEventArgs e)
        {
            var action = GetActionForClearButton(sender);
            _hotKeyManager?.Unregister((int)action);
            SetHotKeyConfig(action, null);
            GetHotKeyTextBox(action).Text = "(none)";
            _config.Save(_logger);
            Log($"Cleared the '{action}' shortcut.");
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (_pendingHotKeyCapture is not HotKeyAction action)
            {
                return;
            }

            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                GetHotKeyTextBox(action).Text = GetHotKeyConfig(action) ?? "(none)";
                _pendingHotKeyCapture = null;
                return;
            }

            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                       Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
            {
                return;
            }

            var modifiers = Keyboard.Modifiers;
            if (modifiers == ModifierKeys.None)
            {
                Log("Shortcuts need at least one modifier (Ctrl, Alt, Shift, or Win).", LogLevel.Warning);
                return;
            }

            _pendingHotKeyCapture = null;
            var binding = GlobalHotKeyManager.Format(modifiers, key);

            _hotKeyManager?.Unregister((int)action);
            if (_hotKeyManager is not null && !_hotKeyManager.Register((int)action, modifiers, key))
            {
                Log($"'{binding}' is already in use by another app — try a different combination.", LogLevel.Warning);
                GetHotKeyTextBox(action).Text = GetHotKeyConfig(action) ?? "(none)";
                RegisterConfiguredHotKey(action, GetHotKeyConfig(action));
                return;
            }

            SetHotKeyConfig(action, binding);
            GetHotKeyTextBox(action).Text = binding;
            _config.Save(_logger);
            Log($"'{action}' shortcut set to {binding}.");
        }

        private HotKeyAction GetActionForSetButton(object sender)
        {
            if (sender == MutePhoneHotKeySetButton) return HotKeyAction.MutePhone;
            if (sender == MuteSystemHotKeySetButton) return HotKeyAction.MuteSystem;
            return HotKeyAction.StartMixer;
        }

        private HotKeyAction GetActionForClearButton(object sender)
        {
            if (sender == MutePhoneHotKeyClearButton) return HotKeyAction.MutePhone;
            if (sender == MuteSystemHotKeyClearButton) return HotKeyAction.MuteSystem;
            return HotKeyAction.StartMixer;
        }

        private System.Windows.Controls.TextBox GetHotKeyTextBox(HotKeyAction action) => action switch
        {
            HotKeyAction.MutePhone => MutePhoneHotKeyBox,
            HotKeyAction.MuteSystem => MuteSystemHotKeyBox,
            _ => StartMixerHotKeyBox
        };

        private string? GetHotKeyConfig(HotKeyAction action) => action switch
        {
            HotKeyAction.MutePhone => _config.MutePhoneHotKey,
            HotKeyAction.MuteSystem => _config.MuteSystemHotKey,
            _ => _config.StartMixerHotKey
        };

        private void SetHotKeyConfig(HotKeyAction action, string? value)
        {
            switch (action)
            {
                case HotKeyAction.MutePhone: _config.MutePhoneHotKey = value; break;
                case HotKeyAction.MuteSystem: _config.MuteSystemHotKey = value; break;
                case HotKeyAction.StartMixer: _config.StartMixerHotKey = value; break;
            }
        }

        private void Log(string message, LogLevel level = LogLevel.Info)
        {
            _logEntries.Add(new LogEntry(message, level));
            if (_logEntries.Count > 0)
            {
                LogListBox.ScrollIntoView(_logEntries[^1]);
            }
        }

        private void OnClosing()
        {
            RestoreOriginalDefaultDevice();
            _hotKeyManager?.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _config.Save(_logger);
            _mixer.Dispose();
            _btManager.Dispose();
            _threadBooster.Dispose();
            _deviceRepository.Dispose();
        }
    }
}
