using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using Orientation = System.Windows.Controls.Orientation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BtAudioMixer.UI
{
    public partial class ConfirmDialog : Window
    {
        private ConfirmDialog() => InitializeComponent();

        /// <summary>Themed message box. Cards: (title, detail) pairs, e.g. a setting and its old → new value.</summary>
        public static bool Show(Window owner, string title, string message, IEnumerable<(string Title, string Detail)> cards,
            string primaryText, bool showCancel = true)
        {
            var dialog = new ConfirmDialog { Owner = owner, Title = title };
            dialog.TitleText.Text = title;
            dialog.MessageText.Text = message;
            dialog.PrimaryButton.Content = primaryText;
            dialog.CancelButton.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;

            foreach (var (cardTitle, detail) in cards)
            {
                var stack = new StackPanel();
                stack.Children.Add(new TextBlock { Text = cardTitle, FontWeight = FontWeights.SemiBold });
                stack.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = (Brush)dialog.FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0) });
                dialog.Cards.Children.Add(new Border
                {
                    Background = (Brush)dialog.FindResource("Surface2"), BorderBrush = (Brush)dialog.FindResource("Line2"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 8), Child = stack,
                });
            }
            if (dialog.Cards.Children.Count == 0) dialog.Cards.Visibility = Visibility.Collapsed;

            return dialog.ShowDialog() == true;
        }

        private void PrimaryButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;
        private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
