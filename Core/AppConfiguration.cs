using BtAudioMixer.Core.Diagnostics;
using System.IO;
using System.Text.Json;

namespace BtAudioMixer.Core
{
    public class AppConfiguration
    {
        private const string ConfigFileName = "config.json";

        public static string ConfigFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BtAudioMixer",
            ConfigFileName);

        public string? PhoneBluetoothDeviceId { get; set; }
        public string? PhoneSourceDeviceId { get; set; }
        public string? SystemSourceDeviceId { get; set; }
        public string? OutputDeviceId { get; set; }
        public float PhoneVolume { get; set; } = 1.0f;
        public float SystemVolume { get; set; } = 1.0f;
        public bool AutoSwitchDefaultDevice { get; set; }
        public string? MutePhoneHotKey { get; set; }
        public string? MuteSystemHotKey { get; set; }
        public string? StartMixerHotKey { get; set; }
        public string? PhoneVolumeUpHotKey { get; set; }
        public string? PhoneVolumeDownHotKey { get; set; }
        public string? SystemVolumeUpHotKey { get; set; }
        public string? SystemVolumeDownHotKey { get; set; }
        public string? PendingDefaultDeviceRestoreId { get; set; }
        public bool PhoneMuted { get; set; }
        public bool SystemMuted { get; set; }
        public bool PlaySoundCues { get; set; } = true;
        public bool LaunchMinimized { get; set; }
        public bool StartWithWindows { get; set; }

        // Settings → Advanced (ranges and defaults live in AdvancedSettings.All).
        public int OutputBufferMs { get; set; }
        public int BufferSafetyMarginMs { get; set; }
        public int MaxVolumePercent { get; set; }
        public int VolumeStepPercent { get; set; }
        public int ReconnectIntervalSeconds { get; set; }
        public int ReconnectWindowMinutes { get; set; }
        public int MeterRefreshMs { get; set; }
        public int LogSummarySeconds { get; set; }
        public int MaxLogSizeMB { get; set; }

        public AppConfiguration()
        {
            // Defaults first; the JSON deserializer then overwrites whatever the file has.
            foreach (var setting in AdvancedSettings.All)
                setting.Set(this, setting.Default);
        }

        /// <summary>Reads a config/backup file. Throws if it isn't valid settings JSON.</summary>
        public static AppConfiguration LoadFrom(string path)
        {
            var config = JsonSerializer.Deserialize<AppConfiguration>(File.ReadAllText(path))
                ?? throw new InvalidDataException("The file is empty.");
            AdvancedSettings.Normalize(config);
            return config;
        }

        /// <summary>Writes a backup: everything except the crash-recovery marker, which belongs to this session only.</summary>
        public void SaveBackup(string path)
        {
            var copy = JsonSerializer.Deserialize<AppConfiguration>(JsonSerializer.Serialize(this))!;
            copy.PendingDefaultDeviceRestoreId = null;
            File.WriteAllText(path, JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
        }

        public static AppConfiguration Load(FileAppLogger logger)
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    return LoadFrom(ConfigFilePath);
                }
            }
            catch (Exception ex)
            {
                logger.LogError("AppConfiguration", "Failed to load configuration; falling back to defaults.", ex);
            }

            return new AppConfiguration();
        }

        public void Save(FileAppLogger logger)
        {
            try
            {
                var directory = Path.GetDirectoryName(ConfigFilePath);
                if (directory is not null && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                logger.LogError("AppConfiguration", "Failed to save configuration.", ex);
            }
        }
    }
}
