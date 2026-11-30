using System.Windows;
using System.Windows.Input;

namespace BtAudioMixer.UI
{
    // Quick controls shown above the tray icon. MainWindow binds its controls to the main window's
    // sliders/mutes and refreshes the status; this class only handles show/hide.
    public partial class TrayFlyout : Window
    {
        private DateTime _hiddenAt;

        public TrayFlyout()
        {
            InitializeComponent();
            Deactivated += (_, _) => HideFlyout();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    HideFlyout();
                }
            };
        }

        public void SetVolumeMaximum(double max)
        {
            PhoneSlider.Maximum = max;
            SystemSlider.Maximum = max;
        }

        public void Toggle()
        {
            if (IsVisible)
            {
                HideFlyout();
                return;
            }

            // Clicking the tray icon while open first deactivates (hides) us; don't immediately reopen.
            if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 300)
            {
                return;
            }

            // ponytail: assumes the taskbar is at the bottom; anchor to its real edge if someone moves it.
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width;
            Top = -10000; // show off-screen first so SizeToContent can measure, then drop into place
            Show();
            UpdateLayout();
            Top = workArea.Bottom - ActualHeight;
            Activate();
        }

        public void HideFlyout()
        {
            if (IsVisible)
            {
                Hide();
                _hiddenAt = DateTime.UtcNow;
            }
        }
    }
}
