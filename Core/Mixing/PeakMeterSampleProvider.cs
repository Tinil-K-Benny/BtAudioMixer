using NAudio.Wave;

namespace BtAudioMixer.Core.Mixing
{
    public sealed class PeakMeterSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private float _peakLevel;

        public PeakMeterSampleProvider(ISampleProvider source) => _source = source;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public float PeakLevel => _peakLevel;

        public int Read(float[] buffer, int offset, int count)
        {
            int samplesRead = _source.Read(buffer, offset, count);

            float peak = 0f;
            for (int i = offset; i < offset + samplesRead; i++)
            {
                float abs = Math.Abs(buffer[i]);
                if (abs > peak)
                {
                    peak = abs;
                }
            }

            _peakLevel = peak;
            return samplesRead;
        }
    }
}
