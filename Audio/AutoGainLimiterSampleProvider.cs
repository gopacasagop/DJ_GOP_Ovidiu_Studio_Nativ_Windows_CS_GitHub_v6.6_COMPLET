using System;
using NAudio.Wave;

namespace DjGopStudio.Audio
{
    public class AutoGainLimiterSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _channels;
        private readonly float _attackCoeff;
        private readonly float _releaseCoeff;
        private readonly float _rmsCoeff;

        private float _rmsEnv = 0.15f;
        private float _currentGain = 1.0f;
        private volatile bool _enabled;

        private const float TargetRms = 0.20f;     // ~ -14 dBFS steady broadcast target
        private const float NoiseGate = 0.035f;    // ignore quiet pauses/breakdowns so volume never jumps
        private const float MinGain = 0.45f;       // -7 dB gentle attenuation
        private const float MaxGain = 1.60f;       // +4 dB gentle boost (no sudden +11 dB blasts)
        private const float LimitThresh = 0.88f;
        private const float LimitCeil = 0.96f;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        public float CurrentGain => _currentGain;

        public AutoGainLimiterSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = Math.Max(1, source.WaveFormat.Channels);
            double sr = Math.Max(8000, source.WaveFormat.SampleRate);
            _rmsCoeff = (float)Math.Exp(-1.0 / (0.800 * sr));
            _attackCoeff = (float)Math.Exp(-1.0 / (0.015 * sr));
            _releaseCoeff = (float)Math.Exp(-1.0 / (4.000 * sr));
        }

        public void Reset()
        {
            _rmsEnv = 0.15f;
            _currentGain = 1.0f;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            if (!_enabled || read <= 0) return read;

            int end = offset + read;
            for (int i = offset; i < end; i += _channels)
            {
                float sq = 0f;
                for (int c = 0; c < _channels && i + c < end; c++)
                {
                    float s = buffer[i + c];
                    sq += s * s;
                }
                sq /= _channels;
                _rmsEnv = _rmsCoeff * _rmsEnv + (1f - _rmsCoeff) * sq;
                float rms = (float)Math.Sqrt(_rmsEnv);

                if (rms > NoiseGate)
                {
                    float desired = Math.Clamp(TargetRms / rms, MinGain, MaxGain);
                    float coeff = desired < _currentGain ? _attackCoeff : _releaseCoeff;
                    _currentGain = coeff * _currentGain + (1f - coeff) * desired;
                }

                float g = _currentGain;
                for (int c = 0; c < _channels && i + c < end; c++)
                {
                    float x = buffer[i + c] * g;
                    float ax = Math.Abs(x);
                    if (ax > LimitThresh)
                    {
                        float excess = (ax - LimitThresh) / (LimitCeil - LimitThresh);
                        float shaped = LimitThresh + (LimitCeil - LimitThresh) * (float)Math.Tanh(excess);
                        x = x >= 0f ? shaped : -shaped;
                    }
                    if (x > 0.99f) x = 0.99f;
                    else if (x < -0.99f) x = -0.99f;
                    buffer[i + c] = x;
                }
            }
            return read;
        }
    }
}
