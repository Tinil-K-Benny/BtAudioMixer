namespace BtAudioMixer.UI
{
    public enum LogLevel
    {
        Info,
        Warning,
        Error
    }

    public sealed class LogEntry
    {
        public DateTime Timestamp { get; }
        public string Message { get; }
        public LogLevel Level { get; }

        public string TimeText => Timestamp.ToString("HH:mm:ss");

        // Tuned for the dark Activity tab.
        private static readonly System.Windows.Media.Brush ErrorBrush = Frozen(0xFF, 0x8A, 0x8A);
        private static readonly System.Windows.Media.Brush WarningBrush = Frozen(0xFF, 0xD1, 0x66);
        private static readonly System.Windows.Media.Brush InfoBrush = Frozen(0xC4, 0xC9, 0xD1);

        private static System.Windows.Media.Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public System.Windows.Media.Brush Foreground => Level switch
        {
            LogLevel.Error => ErrorBrush,
            LogLevel.Warning => WarningBrush,
            _ => InfoBrush
        };

        public LogEntry(string message, LogLevel level)
        {
            Timestamp = DateTime.Now;
            Message = message;
            Level = level;
        }
    }
}
