using System;
using System.Threading;
using NAudio.Wave;

namespace DjGopStudio.Audio
{
    public class VarispeedSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _channels;
        private readonly int _chunkFrames = 2048;
        private readonly float[] _srcBuf; // holds 1 overlap frame + _chunkFrames
        private int _validFrames;
        private double _pos;
        private double _targetRate = 1.0;
        private double _currentRate = 1.0;
        private volatile bool _resetRequested;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public double PlaybackRate
        {
            get => Volatile.Read(ref _targetRate);
            set => Volatile.Write(ref _targetRate, Math.Clamp(value, 0.5, 2.0));
        }

        public VarispeedSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = Math.Max(1, source.WaveFormat.Channels);
            _srcBuf = new float[(_chunkFrames + 2) * _channels];
        }

        public void Reset()
        {
            _resetRequested = true;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (_resetRequested)
            {
                _resetRequested = false;
                _validFrames = 0;
                _pos = 0;
                _currentRate = Volatile.Read(ref _targetRate);
            }

            double target = Volatile.Read(ref _targetRate);
            if (_validFrames == 0 && Math.Abs(target - 1.0) < 0.0002 && Math.Abs(_currentRate - 1.0) < 0.0002)
            {
                _currentRate = 1.0;
                return _source.Read(buffer, offset, count);
            }

            int framesWanted = count / _channels;
            int framesWritten = 0;

            while (framesWritten < framesWanted)
            {
                // Smoothly glide _currentRate towards target (no abrupt pitch jump)
                double diff = target - _currentRate;
                if (Math.Abs(diff) < 0.00005) _currentRate = target;
                else _currentRate += diff * 0.0015;

                int idx0 = (int)Math.Floor(_pos);
                if (idx0 + 1 >= _validFrames)
                {
                    int remain = Math.Max(0, _validFrames - idx0);
                    if (remain > 0 && idx0 > 0)
                    {
                        Array.Copy(_srcBuf, idx0 * _channels, _srcBuf, 0, remain * _channels);
                    }
                    else if (idx0 >= _validFrames && _validFrames > 0)
                    {
                        // Keep last frame for smooth linear interpolation
                        Array.Copy(_srcBuf, (_validFrames - 1) * _channels, _srcBuf, 0, _channels);
                        remain = 1;
                    }
                    else
                    {
                        remain = _validFrames;
                    }

                    int samplesToRead = _chunkFrames * _channels;
                    int maxSpace = _srcBuf.Length - remain * _channels;
                    if (samplesToRead > maxSpace) samplesToRead = maxSpace;
                    int readSamples = samplesToRead > 0 ? _source.Read(_srcBuf, remain * _channels, samplesToRead) : 0;
                    int readFrames = readSamples / _channels;
                    _validFrames = remain + readFrames;
                    _pos -= idx0;
                    if (_pos < 0) _pos = 0;
                    idx0 = 0;

                    if (readFrames == 0 && _validFrames <= 1)
                    {
                        _validFrames = 0;
                        _pos = 0;
                        break;
                    }
                }

                double frac = _pos - idx0;
                int outPos = offset + framesWritten * _channels;
                int s0 = idx0 * _channels;
                int s1 = Math.Min(_validFrames - 1, idx0 + 1) * _channels;

                for (int c = 0; c < _channels; c++)
                {
                    float v0 = _srcBuf[s0 + c];
                    float v1 = _srcBuf[s1 + c];
                    buffer[outPos + c] = (float)(v0 + (v1 - v0) * frac);
                }

                _pos += _currentRate;
                framesWritten++;
            }

            return framesWritten * _channels;
        }
    }
}
