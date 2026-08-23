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

        public System.Windows.Media.Brush Foreground => Level switch
        {
            LogLevel.Error => System.Windows.Media.Brushes.Firebrick,
            LogLevel.Warning => System.Windows.Media.Brushes.DarkGoldenrod,
            _ => System.Windows.Media.Brushes.Black
        };

        public LogEntry(string message, LogLevel level)
        {
            Timestamp = DateTime.Now;
            Message = message;
            Level = level;
        }
    }
}
