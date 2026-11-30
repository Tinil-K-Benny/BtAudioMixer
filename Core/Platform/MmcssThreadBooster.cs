using System.Runtime.InteropServices;

namespace BtAudioMixer.Core.Platform
{
    // Registers audio threads with MMCSS "Pro Audio" so Windows schedules them ahead of normal work.
    // Registration is per thread and ends with the thread, so there's no handle to keep or revert:
    // the render/capture threads are created and torn down with each Start/Stop of the mixer.
    public sealed class MmcssThreadBooster
    {
        private const string ProAudioTaskName = "Pro Audio";
        private const int ErrorThreadAlreadyInTask = 1552;
        private const int AvrtPriorityCritical = 2; // AVRT_PRIORITY: -2..2. (Was 4 → error 87.)

        [DllImport("avrt.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

        [DllImport("avrt.dll", SetLastError = true)]
        private static extern bool AvSetMmThreadPriority(IntPtr avrtHandle, int priority);

        [ThreadStatic] private static bool t_attempted;

        private readonly Diagnostics.FileAppLogger _logger;

        public MmcssThreadBooster(Diagnostics.FileAppLogger logger) => _logger = logger;

        /// <summary>Cheap to call on every buffer: does the work once per thread.</summary>
        public void BoostCurrentThread()
        {
            if (t_attempted) return;
            t_attempted = true;

            uint taskIndex = 0;
            IntPtr handle = AvSetMmThreadCharacteristicsW(ProAudioTaskName, ref taskIndex);
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != ErrorThreadAlreadyInTask) // NAudio may have registered this thread already: fine.
                    _logger.LogWarning("MmcssThreadBooster", $"AvSetMmThreadCharacteristicsW failed (Win32 error {error}); continuing without MMCSS scheduling.");
                return;
            }

            if (!AvSetMmThreadPriority(handle, AvrtPriorityCritical))
                _logger.LogWarning("MmcssThreadBooster", $"AvSetMmThreadPriority failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }
}
