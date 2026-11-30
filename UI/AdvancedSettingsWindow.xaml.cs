using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using Orientation = System.Windows.Controls.Orientation;
using BtAudioMixer.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Documents;

namespace BtAudioMixer.UI
{
    // Edits are held in the text boxes until Apply. Apply writes them to the config, then MainWindow
    // applies the live ones and, if any "needs restart" value changed, restarts the app.
    public partial class AdvancedSettingsWindow : Window
    {
        private sealed class Row
        {
            public required AdvancedSetting Setting;
            public required TextBox Box;
            public required TextBlock Error;
            public required Ellipse ChangedDot;
            public required Button Reset;
            public int? Value; // null while the text isn't a valid number in range
        }

        private readonly AppConfiguration _config;
        private readonly Action<bool> _onApplied;                 // arg: restart needed
        private readonly Action<AppConfiguration> _onRestore;
        private readonly List<Row> _rows = [];

        public AdvancedSettingsWindow(AppConfiguration config, Action<bool> onApplied, Action<AppConfiguration> onRestore)
        {
            InitializeComponent();
            _config = config;
            _onApplied = onApplied;
            _onRestore = onRestore;
            BuildRows();
            Refresh();
            PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        private Brush Res(string key) => (Brush)FindResource(key);

        private void BuildRows()
        {
            foreach (var group in AdvancedSettings.All.GroupBy(s => s.Group))
            {
                Groups.Children.Add(new TextBlock { Text = group.Key, Style = (Style)FindResource("Overline"), Margin = new Thickness(4, Groups.Children.Count == 0 ? 0 : 20, 0, 8) });
                var list = new StackPanel();
                Groups.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(0), Child = list });

                foreach (var setting in group)
                {
                    if (list.Children.Count > 0)
                        list.Children.Add(new Border { Height = 1, Background = Res("Line") });
                    list.Children.Add(BuildRow(setting));
                }
            }
        }

        private UIElement BuildRow(AdvancedSetting setting)
        {
            var box = new TextBox { Style = (Style)FindResource("NumberBox"), Text = setting.Get(_config).ToString() };
            System.Windows.Automation.AutomationProperties.SetName(box, $"{setting.Label} ({setting.Unit})");
            var reset = new Button
            {
                Style = (Style)FindResource("BtnGhost"), Width = 28, Height = 28, Margin = new Thickness(0, 0, 4, 0),
                ToolTip = $"Reset to default ({setting.Default} {setting.Unit})",
                Content = new Path
                {
                    Width = 12, Height = 12, Stretch = Stretch.Uniform, Stroke = Res("Muted"), StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                    Data = Geometry.Parse("M4,12 A8,8 0 1 0 6.3,6.3 M4,4 V8 H8"),
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(reset, $"Reset {setting.Label} to default");

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
            right.Children.Add(reset);
            right.Children.Add(box);
            right.Children.Add(new TextBlock { Text = setting.Unit, Width = 30, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Muted") });
            DockPanel.SetDock(right, Dock.Right);

            var changedDot = new Ellipse { Width = 6, Height = 6, Fill = Res("PcAccent"), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, ToolTip = "Changed, not applied yet" };
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(changedDot);
            title.Children.Add(new TextBlock { Text = setting.Label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

            title.Children.Add(BuildHelp(setting));
            if (setting.NeedsRestart)
            {
                var badge = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Applied when the app restarts" };
                badge.Children.Add(new Path
                {
                    Width = 10, Height = 10, Stretch = Stretch.Uniform, Stroke = Res("Dim"), StrokeThickness = 2.4, VerticalAlignment = VerticalAlignment.Center,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                    Data = Geometry.Parse("M20,12 A8,8 0 1 1 17.7,6.3 M20,4 V8 H16"),
                });
                badge.Children.Add(new TextBlock { Text = "Needs restart", FontSize = 11, Foreground = Res("Dim"), Margin = new Thickness(4, 0, 0, 0) });
                title.Children.Add(badge);
            }

            var error = new TextBlock { Text = $"Enter a whole number from {setting.Min} to {setting.Max}.", FontSize = 12, Foreground = Res("Danger"), Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            var left = new StackPanel();
            left.Children.Add(title);
            left.Children.Add(new TextBlock { Text = setting.Help, FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            left.Children.Add(error);

            var row = new Row { Setting = setting, Box = box, Error = error, ChangedDot = changedDot, Reset = reset };
            _rows.Add(row);
            box.TextChanged += (_, _) => Refresh();
            reset.Click += (_, _) => box.Text = setting.Default.ToString();

            var panel = new DockPanel { Margin = new Thickness(16, 14, 16, 14) };
            panel.Children.Add(right);
            panel.Children.Add(left);
            return panel;
        }

        // "?": hover (or keyboard focus) shows a short description with a "More info" link; clicking it opens the full page.
        // A Popup rather than a ToolTip, because a ToolTip closes before you can reach a link inside it.
        private UIElement BuildHelp(AdvancedSetting setting)
        {
            var help = new Button { Style = (Style)FindResource("HelpButton"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(help, $"About {setting.Label}");
            string summary = setting.Details.Split("\n\n")[0]; // first paragraph; "More info" shows the rest
            System.Windows.Automation.AutomationProperties.SetHelpText(help, summary);

            var more = new Hyperlink(new Run("More info")) { Foreground = Res("PcAccent"), TextDecorations = null, Cursor = System.Windows.Input.Cursors.Hand };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = summary, FontSize = 12, Foreground = Res("Text2"), TextWrapping = TextWrapping.Wrap, LineHeight = 18 });
            text.Children.Add(new TextBlock(more) { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            var card = new Border
            {
                Background = Res("Surface2"), BorderBrush = Res("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(8), MaxWidth = 300, Child = text,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black },
            };
            var popup = new System.Windows.Controls.Primitives.Popup
            {
                PlacementTarget = help, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                HorizontalOffset = -14, VerticalOffset = -4, AllowsTransparency = true, StaysOpen = true, Child = card,
            };

            // Close shortly after the mouse leaves both the "?" and the card, so you can move onto the link.
            var closeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            closeTimer.Tick += (_, _) =>
            {
                if (help.IsMouseOver || card.IsMouseOver || help.IsKeyboardFocused) return;
                popup.IsOpen = false;
                closeTimer.Stop();
            };
            void Open() { popup.IsOpen = true; closeTimer.Start(); }
            void Close() { popup.IsOpen = false; closeTimer.Stop(); }

            help.MouseEnter += (_, _) => Open();
            help.GotKeyboardFocus += (_, _) => Open();
            help.Click += (_, _) => { Close(); ShowMoreInfo(setting); }; // click, Enter or Space
            more.Click += (_, _) => { Close(); ShowMoreInfo(setting); };
            Deactivated += (_, _) => Close();
            return help;
        }

        private void ShowMoreInfo(AdvancedSetting setting)
        {
            string u = setting.Unit;
            ConfirmDialog.Show(this, setting.Label, setting.Details,
                [
                    ("Default", $"{setting.Default} {u}"),
                    ("Allowed range", $"{setting.Min} to {setting.Max} {u}"),
                    ("When it applies", setting.NeedsRestart ? "After the app restarts. Apply offers to restart for you." : "As soon as you press Apply"),
                ],
                "Got it", showCancel: false);
        }

        private void Refresh()
        {
            int changes = 0;
            bool allValid = true;
            foreach (var r in _rows)
            {
                r.Value = int.TryParse(r.Box.Text.Trim(), out int v) && v >= r.Setting.Min && v <= r.Setting.Max ? v : null;
                bool valid = r.Value is not null;
                bool changed = valid && r.Value != r.Setting.Get(_config);
                allValid &= valid;
                if (changed) changes++;

                r.Box.Tag = valid ? null : "invalid";
                r.Error.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
                r.ChangedDot.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
                r.Reset.Visibility = r.Value == r.Setting.Default ? Visibility.Hidden : Visibility.Visible;
            }

            ApplyButton.IsEnabled = changes > 0 && allValid;
            ChangeCountText.Text = !allValid ? "Fix the highlighted value" : changes switch { 0 => "", 1 => "1 change", _ => $"{changes} changes" };
        }

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            var changed = _rows.Where(r => r.Value is int v && v != r.Setting.Get(_config)).ToList();
            var needRestart = changed.Where(r => r.Setting.NeedsRestart).ToList();

            if (needRestart.Count > 0)
            {
                var cards = needRestart.Select(r => (r.Setting.Label, $"{r.Setting.Get(_config)} {r.Setting.Unit}  →  {r.Value} {r.Setting.Unit}"));
                string others = changed.Count > needRestart.Count ? " Your other changes are applied too." : "";
                if (!ConfirmDialog.Show(this, "Restart to apply?",
                        $"{(needRestart.Count == 1 ? "This setting takes" : "These settings take")} effect after the app restarts. If you're mixing, it stops and starts again.{others}",
                        cards, "Restart now"))
                    return; // Cancel: nothing is applied, keep editing.
            }

            foreach (var r in changed)
                r.Setting.Set(_config, r.Value!.Value);

            _onApplied(needRestart.Count > 0);
            Refresh();
        }

        private void ResetAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows)
                r.Box.Text = r.Setting.Default.ToString();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

        private void BackupButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Back up settings",
                FileName = $"BtAudioMixer-settings-{DateTime.Now:yyyy-MM-dd}.json",
                Filter = "Settings backup (*.json)|*.json",
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                _config.SaveBackup(dialog.FileName);
                ConfirmDialog.Show(this, "Settings backed up", $"Saved to {dialog.FileName}. Unapplied changes in this window aren't included.", [], "OK", showCancel: false);
            }
            catch (Exception ex)
            {
                ConfirmDialog.Show(this, "Couldn't save the backup", ex.Message, [], "OK", showCancel: false);
            }
        }

        private void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Restore settings", Filter = "Settings backup (*.json)|*.json" };
            if (dialog.ShowDialog(this) != true) return;

            AppConfiguration restored;
            try
            {
                restored = AppConfiguration.LoadFrom(dialog.FileName);
            }
            catch (Exception ex)
            {
                ConfirmDialog.Show(this, "That isn't a settings backup", $"The file couldn't be read: {ex.Message}", [], "OK", showCancel: false);
                return;
            }

            var cards = AdvancedSettings.All
                .Where(s => s.Get(restored) != s.Get(_config))
                .Select(s => (s.Label, $"{s.Get(_config)} {s.Unit}  →  {s.Get(restored)} {s.Unit}"));
            if (ConfirmDialog.Show(this, "Restore settings and restart?",
                    "Replaces all current settings (devices, volumes, shortcuts, switches and the values below), then restarts the app.",
                    cards, "Restore and restart"))
                _onRestore(restored);
        }
    }
}
