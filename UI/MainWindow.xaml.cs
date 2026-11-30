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
            StartMixer = 3,
            PhoneVolumeUp = 4,
            PhoneVolumeDown = 5,
            SystemVolumeUp = 6,
            SystemVolumeDown = 7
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
        private bool _shownStillRunningTip;
        private List<BtDeviceItem> _phones = new();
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
        private bool _suppressSettingsEvents;

        public MainWindow()
        {
            InitializeComponent();

            LogListBox.ItemsSource = _logEntries;

            _config = AppConfiguration.Load(_logger);
            HealPendingDefaultDeviceRestore();
            HealStartupRegistration();
            _deviceRepository = new AudioDeviceRepository(_logger);
            _threadBooster = new MmcssThreadBooster(_logger);
            _telemetry = new LatencyTelemetry(_logger);
            _btManager = new AudioPlaybackConnectionManager(_logger);
            _btManager.StateChanged += (_, state) => Dispatcher.Invoke(() => OnPhoneStateChanged(state));
            _mixer = new MixerEngine(_telemetry, _threadBooster, _logger, _config.OutputBufferMs, _config.BufferSafetyMarginMs);
            UpdatePhoneStatusDisplay();

            PhoneVolumeSlider.Value = _config.PhoneVolume;
            SystemVolumeSlider.Value = _config.SystemVolume;

            BuildShortcutRows();
            foreach (HotKeyAction action in Enum.GetValues<HotKeyAction>())
            {
                ShowHotKey(action, GetHotKeyConfig(action));
            }

            ApplySavedSettings();

            (_notifyIcon, _trayToggleMixItem) = CreateTrayIcon();

            SystemEvents.SessionEnding += (_, _) => RestoreOriginalDefaultDevice();

            _meterTimer = new DispatcherTimer();
            _meterTimer.Tick += MeterTimer_Tick;
            ApplyLiveAdvancedSettings();

            PreviewKeyDown += Window_PreviewKeyDown;

            Loaded += async (_, _) =>
            {
                await RefreshAllDevicesAsync();
                ApplySavedAutoSwitchSetting();
                InitializeHotKeys();

                if (Environment.GetCommandLineArgs().Contains(Program.RestartedArg))
                {
                    // Came back from a settings restart: show it, so it's obvious the app restarted.
                    SettingsTab.IsSelected = true;
                    Activate();
                    Log("Restarted. New settings are in effect.");
                }
                else if (_config.LaunchMinimized)
                {
                    Hide();
                }
            };
            Closing += MainWindow_Closing;
            StateChanged += MainWindow_StateChanged;
        }

        private (System.Windows.Forms.NotifyIcon, System.Windows.Forms.ToolStripMenuItem) CreateTrayIcon()
        {
            var notifyIcon = new System.Windows.Forms.NotifyIcon
            {
                Text = "Bluetooth Audio Mixer",
                Icon = new System.Drawing.Icon(
                    System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/UI/Assets/AppIcon.ico")).Stream,
                    System.Windows.Forms.SystemInformation.SmallIconSize),
                Visible = true
            };

            notifyIcon.DoubleClick += (_, _) => ShowWindow();
            notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    GetFlyout().Toggle();
                    RefreshFlyout();
                }
            };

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

            if (!_shownStillRunningTip)
            {
                _shownStillRunningTip = true;
                _notifyIcon.ShowBalloonTip(4000, "Still running in the tray",
                    "Closing the window keeps the mixer running. Right-click the tray icon and choose Exit to quit and restore your audio devices.",
                    System.Windows.Forms.ToolTipIcon.Info);
            }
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
                _phones = btDevices.Select(d => new BtDeviceItem(d.Id, d.Name)).ToList();
                UpdatePhoneStatusDisplay();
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
                _config.PendingDefaultDeviceRestoreId = null;
                _config.Save(_logger);
                Log("Restored your previous Windows default playback device.");
            }
            catch (Exception ex)
            {
                // PendingDefaultDeviceRestoreId stays saved, so the next launch retries.
                Log($"Could not restore the previous default playback device (will retry next launch): {ex.Message}", LogLevel.Warning);
            }
            finally
            {
                _originalDefaultDeviceId = null;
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
                _config.PendingDefaultDeviceRestoreId = null;
                _config.Save(_logger);
                Log("Restored the Windows default playback device left switched from a previous session that didn't close cleanly.");
            }
            catch (Exception ex)
            {
                // ponytail: retries every launch if that device is gone for good; add a retry cap if that shows up.
                Log($"Could not restore the leftover default playback device from a previous session: {ex.Message}", LogLevel.Warning);
            }
        }

        // Syncs the checkbox with Windows' real startup-task state, and turns the task on if the
        // config says it should be (e.g. after a re-install, which resets it to off).
        private async void HealStartupRegistration()
        {
            try
            {
                var state = await StartupRegistration.GetStateAsync();
                if (_config.StartWithWindows && state == Windows.ApplicationModel.StartupTaskState.Disabled)
                {
                    state = await StartupRegistration.EnableAsync();
                }

                bool on = StartupRegistration.IsOn(state);
                if (_config.StartWithWindows && !on)
                {
                    Log("Start with Windows is switched off in Windows (Task Manager → Startup apps). Turn it on there.", LogLevel.Warning);
                }

                _config.StartWithWindows = on;
                SetStartupCheckBox(on);
            }
            catch (Exception ex)
            {
                Log($"Could not read the Windows startup setting: {ex.Message}", LogLevel.Warning);
            }
        }

        private void SetStartupCheckBox(bool on)
        {
            _suppressSettingsEvents = true;
            StartWithWindowsCheckBox.IsChecked = on;
            _suppressSettingsEvents = false;
        }

        private static void SelectById(System.Windows.Controls.ComboBox combo, List<AudioDevice> devices, string? id)
        {
            var match = devices.FirstOrDefault(d => d.Id == id) ?? devices.FirstOrDefault(d => d.IsDefault);
            if (match is not null)
            {
                combo.SelectedItem = match;
            }
        }

        // "Connect ▾" / "Change ▾": popup of paired phones, with Disconnect at the bottom when connected.
        private void ConnectPhoneButton_Click(object sender, RoutedEventArgs e)
        {
            var menu = new System.Windows.Controls.ContextMenu
            {
                PlacementTarget = ConnectPhoneButton,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
            };
            menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "Paired phones", Style = (Style)FindResource("MenuHeader") });

            if (_phones.Count == 0)
            {
                menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "None found. Pair one in Windows first.", IsEnabled = false });
            }

            foreach (var phone in _phones)
            {
                bool isCurrent = _btManager.IsConnected && phone.Id == _config.PhoneBluetoothDeviceId;
                var item = new System.Windows.Controls.MenuItem { Header = phone.Name, IsChecked = isCurrent };
                item.Click += async (_, _) =>
                {
                    if (isCurrent)
                    {
                        return;
                    }

                    if (_btManager.IsConnected)
                    {
                        DisconnectPhoneButton_Click(this, new RoutedEventArgs());
                    }

                    await ConnectToPhoneAsync(phone);
                };
                menu.Items.Add(item);
            }

            if (_btManager.IsConnected)
            {
                menu.Items.Add(new System.Windows.Controls.Separator());
                var disconnect = new System.Windows.Controls.MenuItem { Header = "Disconnect", Foreground = Hex("#FF8A8A") };
                disconnect.Click += DisconnectPhoneButton_Click;
                menu.Items.Add(disconnect);
            }

            menu.IsOpen = true;
        }

        private async System.Threading.Tasks.Task ConnectToPhoneAsync(BtDeviceItem device)
        {
            try
            {
                CancelReconnect();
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

            CancelReconnect();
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
            _btManager.Disconnect();

            if (!_mixer.IsRunning || _config.PhoneBluetoothDeviceId is not { } deviceId)
            {
                Log("Phone connection dropped.", LogLevel.Warning);
                return;
            }

            if (_config.ReconnectWindowMinutes == 0) // auto-reconnect turned off in Settings → Advanced
            {
                Log("Phone connection dropped. Stopping the mixer (auto-reconnect is off).", LogLevel.Warning);
                StopMixing();
                return;
            }

            // Keep mixing (PC audio carries on) and keep the default device switched, so the phone's
            // audio lands back in the mix the moment it reconnects.
            Log("Phone connection dropped. Reconnecting; PC audio keeps playing.", LogLevel.Warning);
            _ = ReconnectLoopAsync(deviceId);
        }

        private System.Threading.CancellationTokenSource? _reconnectCts;

        private void CancelReconnect()
        {
            _reconnectCts?.Cancel();
            _reconnectCts = null;
        }

        // Runs on the UI thread (awaits resume there), so no locking against Stop/Disconnect clicks.
        private async System.Threading.Tasks.Task ReconnectLoopAsync(string deviceId)
        {
            CancelReconnect();
            var cts = _reconnectCts = new System.Threading.CancellationTokenSource();
            UpdatePhoneStatusDisplay();
            var window = TimeSpan.FromMinutes(_config.ReconnectWindowMinutes);
            var giveUpAt = DateTime.UtcNow + window;

            while (DateTime.UtcNow < giveUpAt)
            {
                try { await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(_config.ReconnectIntervalSeconds), cts.Token); }
                catch (OperationCanceledException) { return; }

                try
                {
                    await _btManager.ConnectAsync(deviceId);
                    await _btManager.OpenAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogInformation("MainWindow", $"Reconnect attempt failed: {ex.Message}");
                    if (!cts.IsCancellationRequested) _btManager.Disconnect();
                    continue;
                }

                if (cts.IsCancellationRequested) // user stopped/disconnected while we were connecting
                {
                    _btManager.Disconnect();
                    return;
                }

                _reconnectCts = null;
                UpdatePhoneStatusDisplay();
                Log("Phone reconnected.");
                return;
            }

            _reconnectCts = null;
            Log($"Phone didn't come back within {window.TotalMinutes:0} minutes. Stopping the mixer.", LogLevel.Warning);
            if (_mixer.IsRunning) StopMixing();
            UpdatePhoneStatusDisplay();
        }

        private static System.Windows.Media.SolidColorBrush Hex(string hex) =>
            (System.Windows.Media.SolidColorBrush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!;

        // Single place that paints the three states: mixing live / connected but idle / no phone.
        private void UpdatePhoneStatusDisplay()
        {
            bool connected = _btManager.IsConnected;
            bool mixing = _mixer.IsRunning;

            PhoneNameText.Text = connected ? CurrentPhoneName() : "No phone connected";
            PhoneStatusDot.Fill = Hex(connected ? "#3DDC84" : "#737B87");
            PhoneStatusText.Text = _reconnectCts is not null ? "Signal lost · reconnecting…"
                : !connected ? "Pick a paired phone to connect"
                : mixing ? "Connected over Bluetooth" : "Connected · ready to mix";
            PhoneTile.Background = Hex(connected ? "#2A1E14" : "#1F232B");
            PhoneTile.BorderThickness = new Thickness(connected ? 0 : 1);
            PhoneTileIcon.Stroke = Hex(connected ? "#FF9447" : "#737B87");

            DisconnectPhoneButton.Visibility = mixing ? Visibility.Visible : Visibility.Collapsed;
            ConnectPhoneButton.Visibility = mixing ? Visibility.Collapsed : Visibility.Visible;
            ConnectPhoneButtonText.Text = connected ? "Change" : "Connect";
            ConnectPhoneButton.Style = (Style)FindResource(connected ? "BtnSecondary" : "BtnAccent");
            ConnectPhoneButton.Padding = new Thickness(14, 0, 10, 0);

            MixerStatusText.Text = mixing ? "MIXING LIVE" : connected ? "READY" : "NO PHONE";
            MixerStatusText.Foreground = Hex(mixing ? "#3DDC84" : connected ? "#E8EAED" : "#737B87");
            MixerStatusPanel.Background = Hex(mixing ? "#13241B" : "#1B1F26");
            MixerStatusPanel.BorderBrush = Hex(mixing ? "#22553A" : "#2A2F38");

            StartStopButton.Style = (Style)FindResource(mixing ? "BtnStop" : "BtnPrimary");
            StartStopText.Text = mixing ? "Stop mixing" : "Start mixing";
            StartStopIcon.Data = System.Windows.Media.Geometry.Parse(mixing ? "M5,5 H19 V19 H5 Z" : "M7,4 L20,12 L7,20 Z");
            StartStopButton.IsEnabled = connected || mixing;
            if (_trayToggleMixItem is not null)
            {
                _trayToggleMixItem.Text = mixing ? "Stop Mixing" : "Start Mixing";
            }

            PhoneHintText.Text = !connected ? "Waiting for phone" : ChannelHint(_isPhoneMuted, PhoneVolumeSlider.Value, mixing);
            SystemHintText.Text = ChannelHint(_isSystemMuted, SystemVolumeSlider.Value, mixing);
            PhoneVolumeLabel.Foreground = Hex(_isPhoneMuted ? "#5C636E" : "#E8EAED");
            SystemVolumeLabel.Foreground = Hex(_isSystemMuted ? "#5C636E" : "#E8EAED");

            RefreshFlyout();

            FooterText.Text = mixing ? "Closing this window keeps mixing running in the tray."
                : connected ? "Your Windows audio is untouched until you start mixing."
                : "Pair your phone in Windows Bluetooth settings, then Connect.";
        }

        private static string ChannelHint(bool muted, double volume, bool mixing) =>
            muted ? "Muted" : !mixing ? "Not mixing" : volume > 1.0 ? "Boosted" : "Live";

        private string CurrentPhoneName() =>
            _phones.FirstOrDefault(p => p.Id == _config.PhoneBluetoothDeviceId)?.Name ?? "Phone";

        private TrayFlyout? _flyout;

        // Built on first tray click. Its sliders and mutes are two-way bound to the main window's,
        // so all existing volume/mute logic (config, hotkeys, mixer) keeps working unchanged.
        private TrayFlyout GetFlyout()
        {
            if (_flyout is not null)
            {
                return _flyout;
            }

            var f = new TrayFlyout();
            f.PhoneSlider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new System.Windows.Data.Binding("Value") { Source = PhoneVolumeSlider, Mode = System.Windows.Data.BindingMode.TwoWay });
            f.SystemSlider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new System.Windows.Data.Binding("Value") { Source = SystemVolumeSlider, Mode = System.Windows.Data.BindingMode.TwoWay });
            f.PhoneMute.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new System.Windows.Data.Binding("IsChecked") { Source = MutePhoneCheckBox, Mode = System.Windows.Data.BindingMode.TwoWay });
            f.SystemMute.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new System.Windows.Data.Binding("IsChecked") { Source = MuteSystemCheckBox, Mode = System.Windows.Data.BindingMode.TwoWay });
            f.PhoneSlider.ValueChanged += (_, _) => RefreshFlyout();
            f.SystemSlider.ValueChanged += (_, _) => RefreshFlyout();

            f.StartStopButton.Click += (_, _) => StartStopButton_Click(this, new RoutedEventArgs());
            f.OpenButton.Click += (_, _) =>
            {
                f.HideFlyout();
                ShowWindow();
            };
            f.QuitButton.Click += (_, _) =>
            {
                _isExiting = true;
                Close();
            };

            f.SetVolumeMaximum(_config.MaxVolumePercent / 100.0);
            _flyout = f;
            return f;
        }

        private void RefreshFlyout()
        {
            if (_flyout is not { IsVisible: true } f)
            {
                return;
            }

            bool connected = _btManager.IsConnected;
            bool mixing = _mixer.IsRunning;
            f.StatusDot.Fill = Hex(mixing ? "#3DDC84" : connected ? "#E8EAED" : "#737B87");
            f.StatusTitle.Text = mixing ? "Mixing live" : connected ? "Ready to mix" : "No phone connected";
            f.StatusSubtitle.Text = connected
                ? $"{CurrentPhoneName()} · {(OutputCombo.SelectedItem as AudioDevice)?.Name ?? "no output"}"
                : "Open the window to connect a phone";
            f.PhonePercent.Text = $"{PhoneVolumeSlider.Value * 100:0}%";
            f.SystemPercent.Text = $"{SystemVolumeSlider.Value * 100:0}%";
            f.StartStopButton.Style = (Style)FindResource(mixing ? "BtnStop" : "BtnPrimary");
            f.StartStopButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            f.StartStopText.Text = mixing ? "Stop mixing" : "Start mixing";
            f.StartStopButton.IsEnabled = connected || mixing;
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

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

                SetAudioSourceControlsEnabled(false);
                UpdatePhoneStatusDisplay();
                ApplyPhoneVolume();
                ApplySystemVolume();
                _meterTimer.Start();

                if (_config.AutoSwitchDefaultDevice)
                {
                    TrySwitchDefaultDevice(phoneSource);
                }

                PlayCue(880);
                Log($"Mixing '{phoneSource.Name}' + '{systemSource.Name}' -> '{output.Name}'.");
            }
            catch (Exception ex)
            {
                Log($"Failed to start mixer: {ex.Message}", LogLevel.Error);
            }
        }

        private void StopMixing()
        {
            CancelReconnect();
            _mixer.Stop();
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
            PlayCue(440);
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
            if (PhoneVolumeLabel is not null && _btManager is not null)
            {
                PhoneVolumeLabel.Text = $"{e.NewValue * 100:0}";
                PhoneHintText.Text = !_btManager.IsConnected ? "Waiting for phone" : ChannelHint(_isPhoneMuted, e.NewValue, _mixer.IsRunning);
            }

            ApplyPhoneVolume();
        }

        private void SystemVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _config.SystemVolume = (float)e.NewValue;
            if (SystemVolumeLabel is not null && _mixer is not null)
            {
                SystemVolumeLabel.Text = $"{e.NewValue * 100:0}";
                SystemHintText.Text = ChannelHint(_isSystemMuted, e.NewValue, _mixer.IsRunning);
            }

            ApplySystemVolume();
        }

        private void ApplyPhoneVolume() => _mixer.PhoneVolume = _isPhoneMuted ? 0f : (float)PhoneVolumeSlider.Value;

        private void ApplySystemVolume() => _mixer.SystemVolume = _isSystemMuted ? 0f : (float)SystemVolumeSlider.Value;

        private void MutePhoneCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            _isPhoneMuted = MutePhoneCheckBox.IsChecked == true;
            ApplyPhoneVolume();
            UpdatePhoneStatusDisplay();

            if (_suppressSettingsEvents)
            {
                return;
            }

            _config.PhoneMuted = _isPhoneMuted;
            _config.Save(_logger);
            Log(_isPhoneMuted ? "Phone muted." : "Phone unmuted.");
        }

        private void MuteSystemCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            _isSystemMuted = MuteSystemCheckBox.IsChecked == true;
            ApplySystemVolume();
            UpdatePhoneStatusDisplay();

            if (_suppressSettingsEvents)
            {
                return;
            }

            _config.SystemMuted = _isSystemMuted;
            _config.Save(_logger);
            Log(_isSystemMuted ? "System audio muted." : "System audio unmuted.");
        }

        private void ApplySavedSettings()
        {
            _suppressSettingsEvents = true;
            MutePhoneCheckBox.IsChecked = _config.PhoneMuted;
            MuteSystemCheckBox.IsChecked = _config.SystemMuted;
            PlaySoundCuesCheckBox.IsChecked = _config.PlaySoundCues;
            LaunchMinimizedCheckBox.IsChecked = _config.LaunchMinimized;
            StartWithWindowsCheckBox.IsChecked = _config.StartWithWindows; // corrected by HealStartupRegistration once Windows answers
            _suppressSettingsEvents = false;
        }

        private void PlaySoundCuesCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressSettingsEvents)
            {
                return;
            }

            _config.PlaySoundCues = PlaySoundCuesCheckBox.IsChecked == true;
            _config.Save(_logger);
        }

        private void LaunchMinimizedCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressSettingsEvents)
            {
                return;
            }

            _config.LaunchMinimized = LaunchMinimizedCheckBox.IsChecked == true;
            _config.Save(_logger);
        }

        private async void StartWithWindowsCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressSettingsEvents)
            {
                return;
            }

            bool enable = StartWithWindowsCheckBox.IsChecked == true;

            try
            {
                bool on = false;
                if (enable)
                {
                    on = StartupRegistration.IsOn(await StartupRegistration.EnableAsync());
                }
                else
                {
                    await StartupRegistration.DisableAsync();
                }

                if (enable && !on)
                {
                    Log("Windows blocked this: Start with Windows was switched off in Task Manager → Startup apps. Turn it on there.", LogLevel.Warning);
                }
                else
                {
                    Log(on ? "Will start automatically with Windows." : "Will no longer start with Windows.");
                }

                _config.StartWithWindows = on;
                _config.Save(_logger);
                SetStartupCheckBox(on);
            }
            catch (Exception ex)
            {
                Log($"Could not change the Windows startup setting: {ex.Message}", LogLevel.Warning);
                SetStartupCheckBox(_config.StartWithWindows);
            }
        }

        private void PlayCue(double frequency)
        {
            if (!_config.PlaySoundCues || OutputCombo.SelectedItem is not AudioDevice output)
            {
                return;
            }

            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var mmDevice = _deviceRepository.GetDevice(output.Id);
                    var tone = new SignalGenerator(48000, 2) { Type = SignalGeneratorType.Sin, Frequency = frequency, Gain = 0.15 };
                    var limited = new OffsetSampleProvider(tone) { Take = TimeSpan.FromMilliseconds(140) };
                    using var player = new WasapiOut(mmDevice, AudioClientShareMode.Shared, useEventSync: false, latency: 100);
                    player.Init(limited.ToWaveProvider());
                    player.Play();
                    System.Threading.Thread.Sleep(250);
                    player.Stop();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("MainWindow", $"Could not play the start/stop cue: {ex.Message}");
                }
            });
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

                foreach (HotKeyAction action in Enum.GetValues<HotKeyAction>())
                {
                    RegisterConfiguredHotKey(action, GetHotKeyConfig(action));
                }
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
                case HotKeyAction.PhoneVolumeUp:
                    NudgeSlider(PhoneVolumeSlider, VolumeStep);
                    break;
                case HotKeyAction.PhoneVolumeDown:
                    NudgeSlider(PhoneVolumeSlider, -VolumeStep);
                    break;
                case HotKeyAction.SystemVolumeUp:
                    NudgeSlider(SystemVolumeSlider, VolumeStep);
                    break;
                case HotKeyAction.SystemVolumeDown:
                    NudgeSlider(SystemVolumeSlider, -VolumeStep);
                    break;
            }
        }

        private static void NudgeSlider(System.Windows.Controls.Slider slider, double delta) =>
            slider.Value = Math.Clamp(slider.Value + delta, slider.Minimum, slider.Maximum);

        private void HotKeySetButton_Click(object sender, RoutedEventArgs e)
        {
            _pendingHotKeyCapture = GetActionFromTag(sender);
            ShowHotKey(_pendingHotKeyCapture.Value, null, capturing: true);
        }

        private void HotKeyClearButton_Click(object sender, RoutedEventArgs e)
        {
            var action = GetActionFromTag(sender);
            _hotKeyManager?.Unregister((int)action);
            SetHotKeyConfig(action, null);
            ShowHotKey(action, null);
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
                ShowHotKey(action, GetHotKeyConfig(action));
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
                ShowHotKey(action, GetHotKeyConfig(action));
                RegisterConfiguredHotKey(action, GetHotKeyConfig(action));
                return;
            }

            SetHotKeyConfig(action, binding);
            ShowHotKey(action, binding);
            _config.Save(_logger);
            Log($"'{action}' shortcut set to {binding}.");
        }

        private static HotKeyAction GetActionFromTag(object sender) =>
            Enum.Parse<HotKeyAction>((string)((System.Windows.Controls.Button)sender).Tag);

        private sealed record HotKeyRow(System.Windows.Controls.StackPanel Chips, System.Windows.Controls.TextBlock Status,
            System.Windows.Controls.Button SetButton, System.Windows.Controls.Button ClearButton);

        private readonly Dictionary<HotKeyAction, HotKeyRow> _hotKeyRows = new();

        private void BuildShortcutRows()
        {
            (HotKeyAction Action, string Label)[] rows =
            {
                (HotKeyAction.StartMixer, "Start / stop mixing"),
                (HotKeyAction.MutePhone, "Mute phone"),
                (HotKeyAction.MuteSystem, "Mute PC audio"),
                (HotKeyAction.PhoneVolumeUp, "Phone volume up"),
                (HotKeyAction.PhoneVolumeDown, "Phone volume down"),
                (HotKeyAction.SystemVolumeUp, "PC volume up"),
                (HotKeyAction.SystemVolumeDown, "PC volume down"),
            };

            foreach (var (action, label) in rows)
            {
                if (ShortcutRows.Children.Count > 0)
                {
                    ShortcutRows.Children.Add(new System.Windows.Controls.Border { Height = 1, Background = (System.Windows.Media.Brush)FindResource("Line") });
                }

                var clear = new System.Windows.Controls.Button
                {
                    Style = (Style)FindResource("BtnGhost"), Width = 28, Height = 28, Margin = new Thickness(4, 0, 0, 0),
                    Tag = action.ToString(), Content = "✕", FontSize = 11, ToolTip = "Clear shortcut"
                };
                System.Windows.Automation.AutomationProperties.SetName(clear, $"Clear {label} shortcut");
                clear.Click += HotKeyClearButton_Click;

                var set = new System.Windows.Controls.Button
                {
                    Style = (Style)FindResource("BtnSecondary"), MinWidth = 72, Height = 32, Margin = new Thickness(12, 0, 0, 0),
                    Tag = action.ToString()
                };
                System.Windows.Automation.AutomationProperties.SetName(set, $"Set {label} shortcut");
                set.Click += HotKeySetButton_Click;

                var chips = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var status = new System.Windows.Controls.TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

                var row = new System.Windows.Controls.DockPanel { Margin = new Thickness(16, 8, 8, 8) };
                foreach (var right in new UIElement[] { clear, set, chips, status })
                {
                    System.Windows.Controls.DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
                    row.Children.Add(right);
                }
                row.Children.Add(new System.Windows.Controls.TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });

                ShortcutRows.Children.Add(row);
                _hotKeyRows[action] = new HotKeyRow(chips, status, set, clear);
            }
        }

        // Shows a binding like "Ctrl+Shift+Oem5" as key caps [Ctrl] [Shift] [\], or "Not set" / the capture prompt.
        private void ShowHotKey(HotKeyAction action, string? binding, bool capturing = false)
        {
            var row = _hotKeyRows[action];
            row.Chips.Children.Clear();
            bool has = !capturing && !string.IsNullOrEmpty(binding);

            row.Status.Text = capturing ? "Press keys… (Esc cancels)" : has ? "" : "Not set";
            row.Status.Foreground = (System.Windows.Media.Brush)FindResource(capturing ? "PcAccent" : "Dim");
            row.Status.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            row.SetButton.Content = has ? "Change" : "Set";
            row.ClearButton.Visibility = has ? Visibility.Visible : Visibility.Hidden;

            if (!has)
            {
                return;
            }

            foreach (var part in binding!.Split('+'))
            {
                row.Chips.Children.Add(new System.Windows.Controls.Border
                {
                    Background = Hex("#262A32"),
                    BorderBrush = (System.Windows.Media.Brush)FindResource("Line2"),
                    BorderThickness = new Thickness(1, 1, 1, 2),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 3),
                    Margin = new Thickness(4, 0, 0, 0),
                    MinWidth = 24,
                    Child = new System.Windows.Controls.TextBlock
                    {
                        Text = KeyCapLabel(part), FontSize = 11, FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                    }
                });
            }
        }

        private static string KeyCapLabel(string key) => key switch
        {
            "Oem5" or "OemPipe" or "OemBackslash" => "\\",
            "Oem4" or "OemOpenBrackets" => "[",
            "Oem6" or "OemCloseBrackets" => "]",
            "Oem1" or "OemSemicolon" => ";",
            "Oem7" or "OemQuotes" => "'",
            "Oem3" or "OemTilde" => "`",
            "Oem2" or "OemQuestion" => "/",
            "OemPlus" => "=",
            "OemMinus" => "-",
            "OemComma" => ",",
            "OemPeriod" => ".",
            "Up" => "↑",
            "Down" => "↓",
            "Left" => "←",
            "Right" => "→",
            "Prior" or "PageUp" => "PgUp",
            "Next" or "PageDown" => "PgDn",
            "Return" => "Enter",
            _ when key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1]) => key[1].ToString(),
            _ when key.StartsWith("NumPad") => "Num " + key[6..],
            _ => key
        };

        private string? GetHotKeyConfig(HotKeyAction action) => action switch
        {
            HotKeyAction.MutePhone => _config.MutePhoneHotKey,
            HotKeyAction.MuteSystem => _config.MuteSystemHotKey,
            HotKeyAction.StartMixer => _config.StartMixerHotKey,
            HotKeyAction.PhoneVolumeUp => _config.PhoneVolumeUpHotKey,
            HotKeyAction.PhoneVolumeDown => _config.PhoneVolumeDownHotKey,
            HotKeyAction.SystemVolumeUp => _config.SystemVolumeUpHotKey,
            _ => _config.SystemVolumeDownHotKey
        };

        private void SetHotKeyConfig(HotKeyAction action, string? value)
        {
            switch (action)
            {
                case HotKeyAction.MutePhone: _config.MutePhoneHotKey = value; break;
                case HotKeyAction.MuteSystem: _config.MuteSystemHotKey = value; break;
                case HotKeyAction.StartMixer: _config.StartMixerHotKey = value; break;
                case HotKeyAction.PhoneVolumeUp: _config.PhoneVolumeUpHotKey = value; break;
                case HotKeyAction.PhoneVolumeDown: _config.PhoneVolumeDownHotKey = value; break;
                case HotKeyAction.SystemVolumeUp: _config.SystemVolumeUpHotKey = value; break;
                case HotKeyAction.SystemVolumeDown: _config.SystemVolumeDownHotKey = value; break;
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

        private double VolumeStep => _config.VolumeStepPercent / 100.0;

        // ---- Settings → Advanced ----

        private AdvancedSettingsWindow? _advancedWindow;
        private AppConfiguration? _pendingRestore;

        private void AdvancedSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_advancedWindow is not null) { _advancedWindow.Activate(); return; }
            _advancedWindow = new AdvancedSettingsWindow(_config, OnAdvancedApplied, OnRestoreRequested) { Owner = this };
            _advancedWindow.Closed += (_, _) => _advancedWindow = null;
            _advancedWindow.Show();
        }

        private void OnAdvancedApplied(bool restart)
        {
            _config.Save(_logger);
            ApplyLiveAdvancedSettings();
            Log("Advanced settings applied.");
            if (restart) RestartApp();
        }

        private void OnRestoreRequested(AppConfiguration restored)
        {
            _pendingRestore = restored; // written in OnClosing, after the teardown has saved its own state
            RestartApp();
        }

        // Settings that can change while running. The rest (marked "Needs restart") are read once at startup.
        private void ApplyLiveAdvancedSettings()
        {
            _logger.MaxLogBytes = _config.MaxLogSizeMB * 1024L * 1024L;
            _telemetry.SummaryIntervalMs = _config.LogSummarySeconds * 1000L;
            _meterTimer.Interval = TimeSpan.FromMilliseconds(_config.MeterRefreshMs);

            double max = _config.MaxVolumePercent / 100.0;
            PhoneVolumeSlider.Maximum = max;
            SystemVolumeSlider.Maximum = max;
            _flyout?.SetVolumeMaximum(max);
        }

        private void RestartApp()
        {
            Program.RestartRequested = true;
            _isExiting = true;
            Close(); // same teardown as tray Exit; Program relaunches once the app has shut down
        }

        private void OnClosing()
        {
            if (_mixer.IsRunning)
            {
                StopMixing(); // same teardown as the Stop button: disconnect phone first, then restore default
            }

            RestoreOriginalDefaultDevice();
            _flyout?.Close(); // a hidden window would otherwise keep the process alive
            _hotKeyManager?.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _config.Save(_logger);
            if (_pendingRestore is not null)
            {
                _pendingRestore.PendingDefaultDeviceRestoreId = _config.PendingDefaultDeviceRestoreId; // keep this PC's crash-recovery marker
                _pendingRestore.Save(_logger);
            }
            _mixer.Dispose();
            _btManager.Dispose();
            _deviceRepository.Dispose();
        }
    }
}
