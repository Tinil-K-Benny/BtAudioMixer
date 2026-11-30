using Windows.ApplicationModel;

namespace BtAudioMixer.Core.Platform
{
    // "Start with Windows" via the package's startup task (declared in SparsePackage/AppxManifest.xml).
    // Not the HKCU Run key: this app runs with package identity, so its registry writes land in the
    // package's private hive and Windows never sees them. That was why startup "didn't work".
    public static class StartupRegistration
    {
        private const string TaskId = "BtAudioMixerStartup";

        public static async Task<StartupTaskState> GetStateAsync() => (await StartupTask.GetAsync(TaskId)).State;

        public static bool IsOn(StartupTaskState state) =>
            state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

        /// <summary>Returns the resulting state. DisabledByUser/ByPolicy means only Windows settings can turn it on.</summary>
        public static async Task<StartupTaskState> EnableAsync() => await (await StartupTask.GetAsync(TaskId)).RequestEnableAsync();

        public static async Task DisableAsync() => (await StartupTask.GetAsync(TaskId)).Disable();
    }
}
