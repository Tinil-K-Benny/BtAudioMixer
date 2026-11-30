namespace BtAudioMixer.Core
{
    /// <summary>One tunable shown in Settings → Advanced. Stored as an int on <see cref="AppConfiguration"/>.</summary>
    /// <param name="Help">One line under the name.</param>
    /// <param name="Details">The "?" explanation: what it does and when to change it.</param>
    public sealed record AdvancedSetting(
        string Group, string Label, string Help, string Details, string Unit,
        int Min, int Max, int Default, bool NeedsRestart,
        Func<AppConfiguration, int> Get, Action<AppConfiguration, int> Set);

    // The one list the Advanced window is built from. Add a row here + a property on AppConfiguration to expose a new knob.
    public static class AdvancedSettings
    {
        public static readonly AdvancedSetting[] All =
        [
            new("Audio", "Output delay", "Lower means less delay; too low crackles.",
                "How much audio the app keeps queued for your headphones before it plays.\n\n" +
                "Smaller = the phone and PC sound reach you sooner. Too small and the queue runs dry, which you hear as crackles or pops.\n\n" +
                "Hear crackles? Raise it to 40–60. Want less lag and it sounds clean? Try 20.",
                "ms", 10, 200, 30, true, c => c.OutputBufferMs, (c, v) => c.OutputBufferMs = v),
            new("Audio", "Buffer safety margin", "Extra room for timing jitter between devices.",
                "Your phone's audio, PC audio and headphones each run on their own clock, and they drift slightly apart. " +
                "This is spare room in each channel's buffer to absorb that.\n\n" +
                "It's also the most extra delay the drift can build up before the app catches up by skipping a few milliseconds.\n\n" +
                "Occasional small skips or clicks? Raise it. Otherwise leave it.",
                "ms", 0, 100, 15, true, c => c.BufferSafetyMarginMs, (c, v) => c.BufferSafetyMarginMs = v),
            new("Audio", "Volume slider maximum", "How far the sliders can boost above 100%.",
                "The top of the Phone and PC volume sliders, in the main window and the tray flyout.\n\n" +
                "Above 100% boosts quiet sources. Very loud boosted audio is softly limited so it doesn't harshly clip, but it can still sound squashed.",
                "%", 100, 200, 150, false, c => c.MaxVolumePercent, (c, v) => c.MaxVolumePercent = v),
            new("Audio", "Shortcut volume step", "Change per volume-shortcut press.",
                "How much one press of a volume-up or volume-down keyboard shortcut moves the slider.\n\n" +
                "Smaller steps give finer control; bigger ones get there in fewer presses.",
                "%", 1, 25, 5, false, c => c.VolumeStepPercent, (c, v) => c.VolumeStepPercent = v),

            new("Connection", "Reconnect retry interval", "Time between reconnect attempts.",
                "If your phone's Bluetooth drops while mixing (for example you walk out of range), the app keeps PC audio playing and tries to reconnect the phone this often.\n\n" +
                "Shorter = the phone comes back sooner after you return, at the cost of a few more Bluetooth attempts.",
                "s", 1, 30, 3, false, c => c.ReconnectIntervalSeconds, (c, v) => c.ReconnectIntervalSeconds = v),
            new("Connection", "Keep trying to reconnect for", "Then mixing stops. 0 turns auto-reconnect off.",
                "How long the app keeps retrying after the phone drops. When this runs out, mixing stops and your normal audio device is restored.\n\n" +
                "0 turns auto-reconnect off: mixing stops as soon as the phone drops.",
                "min", 0, 30, 2, false, c => c.ReconnectWindowMinutes, (c, v) => c.ReconnectWindowMinutes = v),

            new("Display & logging", "Level meter refresh", "How often the level meters redraw.",
                "How often the green level meters under each slider update while mixing.\n\n" +
                "Lower is smoother (16 ≈ 60 fps). Higher uses a little less CPU. This doesn't affect the sound.",
                "ms", 16, 500, 80, false, c => c.MeterRefreshMs, (c, v) => c.MeterRefreshMs = v),
            new("Display & logging", "Dropout summary interval", "How often dropout counts go to the log.",
                "While mixing, the app counts moments where a channel had no audio ready (underruns) or too much (overruns), and writes one summary line to the log this often.\n\n" +
                "Underruns are normal while the phone is silent. Lower it when troubleshooting crackles; raise it for a quieter log.",
                "s", 1, 300, 10, false, c => c.LogSummarySeconds, (c, v) => c.LogSummarySeconds = v),
            new("Display & logging", "Log file size limit", "When reached, the log starts fresh.",
                "The app keeps a log at %APPDATA%\\BtAudioMixer\\error_log.txt for troubleshooting. When it reaches this size it's renamed to error_log.txt.old (replacing the previous one) and a new log starts.\n\n" +
                "So the most disk it uses is about twice this number.",
                "MB", 1, 100, 5, false, c => c.MaxLogSizeMB, (c, v) => c.MaxLogSizeMB = v),
        ];

        /// <summary>Clamp every value into range: config.json and backups can be hand-edited.</summary>
        public static void Normalize(AppConfiguration config)
        {
            foreach (var s in All)
                s.Set(config, Math.Clamp(s.Get(config), s.Min, s.Max));
        }
    }
}
