using System.Collections.Concurrent;
using System.Threading;

namespace BtAudioMixer.Core.Diagnostics
{
    public sealed class LatencyTelemetry
    {
        private sealed class ChannelState
        {
            public long UnderrunCount;
            public long OverrunCount;
            public long UnderrunsSinceLog;
            public long OverrunsSinceLog;
            public long LastLogTick = Environment.TickCount64;
        }

        // Reports arrive from the audio render thread, every 10ms while a source is silent:
        // never touch the disk per event, log one summary per interval instead.
        public long SummaryIntervalMs { get; set; } = 10_000; // Settings → Advanced

        private readonly ConcurrentDictionary<string, ChannelState> _channels = new();
        private readonly FileAppLogger _logger;

        public LatencyTelemetry(FileAppLogger logger)
        {
            _logger = logger;
        }

        public void ReportUnderrun(string channelId, double shortfallMilliseconds)
        {
            var channel = GetOrAddChannel(channelId);
            Interlocked.Increment(ref channel.UnderrunCount);
            Interlocked.Increment(ref channel.UnderrunsSinceLog);
            MaybeLogSummary(channelId, channel);
        }

        public void ReportOverrun(string channelId, int discardedBytes)
        {
            var channel = GetOrAddChannel(channelId);
            Interlocked.Increment(ref channel.OverrunCount);
            Interlocked.Increment(ref channel.OverrunsSinceLog);
            MaybeLogSummary(channelId, channel);
        }

        private void MaybeLogSummary(string channelId, ChannelState channel)
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref channel.LastLogTick);
            if (now - last < SummaryIntervalMs || Interlocked.CompareExchange(ref channel.LastLogTick, now, last) != last)
            {
                return;
            }

            long underruns = Interlocked.Exchange(ref channel.UnderrunsSinceLog, 0);
            long overruns = Interlocked.Exchange(ref channel.OverrunsSinceLog, 0);
            _logger.LogWarning("LatencyTelemetry",
                $"Channel '{channelId}': {underruns} underruns, {overruns} overruns in the last {(now - last) / 1000}s (underruns are expected while the source is silent).");
        }

        public void RemoveChannel(string channelId)
        {
            _channels.TryRemove(channelId, out _);
        }

        private ChannelState GetOrAddChannel(string channelId)
        {
            return _channels.GetOrAdd(channelId, static _ => new ChannelState());
        }
    }
}
