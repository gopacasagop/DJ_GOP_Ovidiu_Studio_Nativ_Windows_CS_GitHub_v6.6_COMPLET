using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DjGopStudio.Audio
{
    internal class DeckChannelProvider : ISampleProvider
    {
        private readonly ISampleProvider _chain;
        private readonly object _readLock = new object();
        private volatile bool _playing;
        private volatile bool _disposed;
        private bool _endedFired;

        public WaveFormat WaveFormat => _chain.WaveFormat;
        public bool IsPlaying => _playing && !_disposed;
        public event Action ReachedEnd;

        public DeckChannelProvider(ISampleProvider chain, bool startPlaying)
        {
            _chain = chain;
            _playing = startPlaying;
        }

        public void Play() { if (!_disposed) { _endedFired = false; _playing = true; } }
        public void Pause() { _playing = false; }
        public void MarkDisposed() { _disposed = true; _playing = false; }

        public int Read(float[] buffer, int offset, int count)
        {
            if (_disposed || !_playing)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }

            int read = 0;
            lock (_readLock)
            {
                if (_disposed || !_playing)
                {
                    Array.Clear(buffer, offset, count);
                    return count;
                }
                try { read = _chain.Read(buffer, offset, count); }
                catch { read = 0; }
            }

            if (read < count)
            {
                Array.Clear(buffer, offset + read, count - read);
                if (read == 0 && !_endedFired && _playing && !_disposed)
                {
                    _endedFired = true;
                    _playing = false;
                    ReachedEnd?.Invoke();
                }
            }
            return count;
        }
    }

    public class NativeDeckPlayer : IDisposable
    {
        private readonly object _lock = new object();
        private readonly SpectrumAnalyzer _analyzer;
        private PersistentDeviceBus _bus;
        private DeckChannelProvider _channel;
        private AudioFileReader _reader;
        private long _loadGeneration;
        private VarispeedSampleProvider _varispeed;
        private EqualizerSampleProvider _eq;
        private AutoGainLimiterSampleProvider _agc;
        private VolumeSampleProvider _volProvider;
        private MeteringSampleProvider _meter;

        private sealed class OutgoingFade
        {
            public PersistentDeviceBus Bus;
            public DeckChannelProvider Channel;
            public VolumeSampleProvider Vol;
            public AudioFileReader Reader;
            public float Factor = 1.0f;
            public CancellationTokenSource Cts = new CancellationTokenSource();
        }
        private readonly List<OutgoingFade> _outgoingFades = new List<OutgoingFade>();

        private string _currentFile;
        private string _deviceId = "";
        private float _baseVolume = 1.0f;
        private float _fadeMultiplier = 1.0f;
        private float _externalMultiplier = 1.0f;
        private double _playbackRate = 1.0;
        private bool _isMasterRouted = true;
        private bool _eqEnabled;
        private bool _agcEnabled;
        private float[] _eqBands = new float[10];

        public event Action TrackEnded;
        public event Action PlaybackStarted;
        public event Action<string> LoadFailed;

        public NativeDeckPlayer(SpectrumAnalyzer analyzer = null)
        {
            _analyzer = analyzer;
        }

        public string CurrentFile => _currentFile;
        public bool IsPlaying => _channel != null && _channel.IsPlaying;
        public float VuPeak => IsPlaying && _meter != null ? _meter.Peak : 0f;
        public double PlaybackRate => _playbackRate;

        public TimeSpan CurrentTime
        {
            get { lock (_lock) { return _reader?.CurrentTime ?? TimeSpan.Zero; } }
        }

        public TimeSpan TotalTime
        {
            get { lock (_lock) { return _reader?.TotalTime ?? TimeSpan.Zero; } }
        }

        public void SetDeviceTarget(string deviceId, string masterDeviceId)
        {
            lock (_lock)
            {
                _deviceId = deviceId ?? "";
                _isMasterRouted = NativeAudioDeviceManager.IsMasterDevice(_deviceId, masterDeviceId);
            }
        }

        public void SetDevice(string deviceId, string masterDeviceId)
        {
            string fileToReload = null;
            bool wasPlaying = false;
            TimeSpan pos = TimeSpan.Zero;
            lock (_lock)
            {
                string nextId = deviceId ?? "";
                bool nextMaster = NativeAudioDeviceManager.IsMasterDevice(nextId, masterDeviceId);
                if (nextId == _deviceId && nextMaster == _isMasterRouted) return;
                wasPlaying = IsPlaying;
                pos = CurrentTime;
                _deviceId = nextId;
                _isMasterRouted = nextMaster;
                if (!string.IsNullOrEmpty(_currentFile) && File.Exists(_currentFile))
                    fileToReload = _currentFile;
            }
            if (fileToReload != null) LoadAsync(fileToReload, masterDeviceId, wasPlaying, deviceId, pos);
        }

        public void Load(string filePath, string masterDeviceId, bool autoPlay)
        {
            LoadAsync(filePath, masterDeviceId, autoPlay, null, TimeSpan.Zero);
        }

        public void LoadAsync(string filePath, string masterDeviceId, bool autoPlay, string targetDeviceId = null, TimeSpan startPos = default, double crossfadeOutSec = 0.0)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            long gen;
            string devId;
            float baseVol, extMult;
            bool eqEn, agcEn;
            float[] eqCopy = new float[10];
            PersistentDeviceBus oldBus;
            DeckChannelProvider oldCh;
            VolumeSampleProvider oldVol;
            AudioFileReader oldReader;
            bool doCrossfade = false;
            OutgoingFade fadeObj = null;

            lock (_lock)
            {
                gen = ++_loadGeneration;
                if (targetDeviceId != null) _deviceId = targetDeviceId;
                devId = _deviceId;
                _currentFile = filePath;
                _fadeMultiplier = crossfadeOutSec > 0.1 && autoPlay ? 0.02f : 1.0f;
                baseVol = _baseVolume;
                extMult = _externalMultiplier;
                eqEn = _eqEnabled;
                agcEn = _agcEnabled;
                Array.Copy(_eqBands, eqCopy, 10);

                oldBus = _bus; _bus = null;
                oldCh = _channel; _channel = null;
                oldVol = _volProvider; _volProvider = null;
                oldReader = _reader; _reader = null;
                _varispeed = null; _eq = null; _agc = null; _meter = null;

                if (crossfadeOutSec > 0.1 && oldBus != null && oldCh != null && oldCh.IsPlaying && oldVol != null && oldReader != null)
                {
                    doCrossfade = true;
                    fadeObj = new OutgoingFade { Bus = oldBus, Channel = oldCh, Vol = oldVol, Reader = oldReader, Factor = 1.0f };
                    _outgoingFades.Add(fadeObj);
                }
            }

            if (doCrossfade && fadeObj != null)
            {
                oldReader = null; // owned by fade task now
                double durSec = Math.Clamp(crossfadeOutSec, 0.5, 30.0);
                var captured = fadeObj;
                Task.Run(async () =>
                {
                    try
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        while (!captured.Cts.IsCancellationRequested)
                        {
                            double t = Math.Clamp(sw.Elapsed.TotalSeconds / durSec, 0.0, 1.0);
                            // Equal-power fade out curve
                            float factor = (float)Math.Cos(t * 0.5 * Math.PI);
                            if (t >= 1.0) factor = 0f;
                            lock (_lock)
                            {
                                captured.Factor = factor;
                                captured.Vol.Volume = Math.Clamp(_baseVolume * _externalMultiplier * factor, 0f, 2.5f);
                            }
                            if (t >= 1.0 || !captured.Channel.IsPlaying) break;
                            await Task.Delay(40, captured.Cts.Token).ConfigureAwait(false);
                        }
                    }
                    catch { }
                    finally
                    {
                        captured.Channel.MarkDisposed();
                        captured.Bus.RemoveInput(captured.Channel);
                        try { captured.Reader.Dispose(); } catch { }
                        try { captured.Cts.Dispose(); } catch { }
                        lock (_lock) { _outgoingFades.Remove(captured); }
                    }
                });
            }
            else
            {
                if (oldCh != null) oldCh.MarkDisposed();
                if (oldBus != null && oldCh != null) oldBus.RemoveInput(oldCh);
            }

            Task.Run(() =>
            {
                try { oldReader?.Dispose(); } catch { }

                lock (_lock) { if (gen != _loadGeneration) return; }
                if (!File.Exists(filePath)) return;

                AudioFileReader newReader = null;
                try
                {
                    bool isMaster = NativeAudioDeviceManager.IsMasterDevice(devId, masterDeviceId);
                    var bus = AudioMixerBusManager.GetOrCreateBus(devId, masterDeviceId);
                    if (bus == null) return;

                    newReader = new AudioFileReader(filePath);
                    if (startPos > TimeSpan.Zero && startPos < newReader.TotalTime)
                        newReader.CurrentTime = startPos;

                    ISampleProvider chain = newReader;
                    if (chain.WaveFormat.Channels == 1)
                        chain = new MonoToStereoSampleProvider(chain);
                    if (chain.WaveFormat.SampleRate != bus.MixFormat.SampleRate)
                        chain = new WdlResamplingSampleProvider(chain, bus.MixFormat.SampleRate);

                    var newVarispeed = new VarispeedSampleProvider(chain);
                    chain = newVarispeed;

                    var newEq = new EqualizerSampleProvider(chain);
                    newEq.SetBands(eqCopy, eqEn && isMaster);
                    chain = newEq;

                    var newAgc = new AutoGainLimiterSampleProvider(chain) { Enabled = agcEn };
                    chain = newAgc;

                    var newVol = new VolumeSampleProvider(chain)
                    {
                        Volume = Math.Clamp(baseVol * extMult * (crossfadeOutSec > 0.1 && autoPlay ? 0.02f : 1.0f), 0f, 2.5f)
                    };
                    chain = newVol;

                    var newMeter = new MeteringSampleProvider(chain, _analyzer);
                    chain = newMeter;

                    var newCh = new DeckChannelProvider(chain, autoPlay);
                    newCh.ReachedEnd += () =>
                    {
                        lock (_lock) { if (gen != _loadGeneration) return; }
                        TrackEnded?.Invoke();
                    };

                    lock (_lock)
                    {
                        if (gen != _loadGeneration)
                        {
                            newCh.MarkDisposed();
                            try { newReader.Dispose(); } catch { }
                            return;
                        }
                        // Apply latest pitch rate set while loading (fixes stuck pitch bug!)
                        newVarispeed.PlaybackRate = _playbackRate;
                        newAgc.Enabled = _agcEnabled;
                        newEq.SetBands(_eqBands, _eqEnabled && isMaster);
                        _isMasterRouted = isMaster;
                        _bus = bus;
                        _reader = newReader;
                        _varispeed = newVarispeed;
                        _eq = newEq;
                        _agc = newAgc;
                        _volProvider = newVol;
                        _meter = newMeter;
                        _channel = newCh;
                        ApplyVolume();
                        bus.AddInput(newCh);
                    }
                    if (autoPlay) PlaybackStarted?.Invoke();
                }
                catch (Exception ex)
                {
                    App.LogCrash("NativeDeckPlayer.LoadAsync", ex);
                    try { newReader?.Dispose(); } catch { }
                    lock (_lock) { if (gen != _loadGeneration) return; }
                    LoadFailed?.Invoke(Path.GetFileNameWithoutExtension(filePath));
                }
            });
        }

        public void Play() { lock (_lock) { _channel?.Play(); } }
        public void Pause() { lock (_lock) { _channel?.Pause(); } }
        private void CancelOutgoingFadesLocked()
        {
            foreach (var f in _outgoingFades)
            {
                try { f.Cts.Cancel(); } catch { }
                f.Channel.MarkDisposed();
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                CancelOutgoingFadesLocked();
                _channel?.Pause();
                if (_reader != null) { try { _reader.CurrentTime = TimeSpan.Zero; } catch { } }
                _varispeed?.Reset();
                _fadeMultiplier = 1.0f;
                ApplyVolume();
            }
        }

        public void Seek(double fraction)
        {
            lock (_lock)
            {
                if (_reader == null || _reader.TotalTime.TotalSeconds <= 0) return;
                double sec = Math.Clamp(fraction, 0.0, 1.0) * _reader.TotalTime.TotalSeconds;
                try
                {
                    _reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(sec, 0.0, Math.Max(0.0, _reader.TotalTime.TotalSeconds - 0.05)));
                    _varispeed?.Reset();
                }
                catch { }
            }
        }

        public void SeekSeconds(double seconds)
        {
            lock (_lock)
            {
                if (_reader == null) return;
                try
                {
                    _reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(seconds, 0.0, Math.Max(0.0, _reader.TotalTime.TotalSeconds - 0.05)));
                    _varispeed?.Reset();
                }
                catch { }
            }
        }

        public void RefreshMasterRouting(string masterDeviceId)
        {
            string fileToReload = null;
            bool wasPlaying = false;
            TimeSpan pos = TimeSpan.Zero;
            lock (_lock)
            {
                _isMasterRouted = NativeAudioDeviceManager.IsMasterDevice(_deviceId, masterDeviceId);
                _eq?.SetBands(_eqBands, _eqEnabled && _isMasterRouted);
                if (string.IsNullOrEmpty(_deviceId) && !string.IsNullOrEmpty(_currentFile) && File.Exists(_currentFile))
                {
                    wasPlaying = IsPlaying;
                    pos = CurrentTime;
                    fileToReload = _currentFile;
                }
            }
            if (fileToReload != null) LoadAsync(fileToReload, masterDeviceId, wasPlaying, "", pos);
        }

        public void SetPlaybackRate(double rate)
        {
            lock (_lock)
            {
                _playbackRate = Math.Clamp(rate, 0.84, 1.16);
                if (_varispeed != null) _varispeed.PlaybackRate = _playbackRate;
            }
        }

        public void SetAgcEnabled(bool enabled)
        {
            lock (_lock)
            {
                _agcEnabled = enabled;
                if (_agc != null) _agc.Enabled = enabled;
            }
        }

        public void SetVolume(float volume) { lock (_lock) { _baseVolume = Math.Clamp(volume, 0f, 2.0f); ApplyVolume(); } }
        public void SetFadeMultiplier(float mult) { lock (_lock) { _fadeMultiplier = Math.Clamp(mult, 0f, 1f); ApplyVolume(); } }
        public float GetFadeMultiplier() { lock (_lock) { return _fadeMultiplier; } }
        public void SetExternalMultiplier(float mult) { lock (_lock) { _externalMultiplier = Math.Clamp(mult, 0f, 1.5f); ApplyVolume(); } }

        private void ApplyVolume()
        {
            if (_volProvider != null)
                _volProvider.Volume = Math.Clamp(_baseVolume * _fadeMultiplier * _externalMultiplier, 0f, 2.5f);
            foreach (var f in _outgoingFades)
                f.Vol.Volume = Math.Clamp(_baseVolume * _externalMultiplier * f.Factor, 0f, 2.5f);
        }

        public void UpdateEq(float[] bands, bool enabled)
        {
            lock (_lock)
            {
                _eqEnabled = enabled;
                if (bands != null) Array.Copy(bands, _eqBands, Math.Min(10, bands.Length));
                _eq?.SetBands(_eqBands, _eqEnabled && _isMasterRouted);
            }
        }

        public void Dispose()
        {
            PersistentDeviceBus oldBus;
            DeckChannelProvider oldCh;
            AudioFileReader oldReader;
            lock (_lock)
            {
                _loadGeneration++;
                CancelOutgoingFadesLocked();
                oldBus = _bus; _bus = null;
                oldCh = _channel; _channel = null;
                oldReader = _reader; _reader = null;
                _varispeed = null; _eq = null; _agc = null; _volProvider = null; _meter = null;
            }
            if (oldCh != null) oldCh.MarkDisposed();
            if (oldBus != null && oldCh != null) oldBus.RemoveInput(oldCh);
            try { oldReader?.Dispose(); } catch { }
        }
    }
}
