using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DjGopStudio.Audio
{
    internal class RecordingTapSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly object _recLock = new object();
        private WaveFileWriter _writer;
        private string _tempWavPath;
        private string _finalPath;
        private bool _convertToMp3;
        private volatile bool _isRecording;
        private float[] _clampBuf = new float[8192];

        public WaveFormat WaveFormat => _source.WaveFormat;
        public bool IsRecording => _isRecording;
        public DateTime StartedUtc { get; private set; }
        public event Action<string> RecordingStoppedInfo;

        public RecordingTapSampleProvider(ISampleProvider source)
        {
            _source = source;
        }

        public bool Start(string finalPath, bool convertToMp3)
        {
            lock (_recLock)
            {
                if (_isRecording) return false;
                try
                {
                    string dir = Path.GetDirectoryName(finalPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    _finalPath = finalPath;
                    _convertToMp3 = convertToMp3;
                    _tempWavPath = convertToMp3 ? Path.ChangeExtension(finalPath, ".rec_tmp.wav") : finalPath;
                    var pcmFmt = new WaveFormat(WaveFormat.SampleRate, 16, WaveFormat.Channels);
                    _writer = new WaveFileWriter(_tempWavPath, pcmFmt);
                    StartedUtc = DateTime.UtcNow;
                    _isRecording = true;
                    return true;
                }
                catch (Exception ex)
                {
                    App.LogCrash("RecordingTap.Start", ex);
                    StopInternal(false);
                    return false;
                }
            }
        }

        public void Stop()
        {
            lock (_recLock) { StopInternal(true); }
        }

        private void StopInternal(bool notify)
        {
            if (!_isRecording && _writer == null) return;
            _isRecording = false;
            var w = _writer;
            _writer = null;
            string wavPath = _tempWavPath;
            string finalPath = _finalPath;
            bool toMp3 = _convertToMp3;

            try { w?.Flush(); } catch { }
            try { w?.Dispose(); } catch { }

            if (!notify || string.IsNullOrEmpty(wavPath) || !File.Exists(wavPath)) return;

            if (toMp3)
            {
                RecordingStoppedInfo?.Invoke("⏳ Se convertește înregistrarea în MP3...");
                Task.Run(() =>
                {
                    try
                    {
                        MediaFoundationApi.Startup();
                        using var reader = new AudioFileReader(wavPath);
                        MediaFoundationEncoder.EncodeToMp3(reader, finalPath, 192000);
                        try { File.Delete(wavPath); } catch { }
                        RecordingStoppedInfo?.Invoke($"💾 Înregistrare MP3 salvată: {Path.GetFileName(finalPath)}");
                    }
                    catch (Exception ex)
                    {
                        App.LogCrash("RecordingTap.ToMp3", ex);
                        string fallback = Path.ChangeExtension(finalPath, ".wav");
                        try { File.Move(wavPath, fallback, true); } catch { }
                        RecordingStoppedInfo?.Invoke($"⚠️ Codec MP3 indisponibil; salvat ca WAV: {Path.GetFileName(fallback)}");
                    }
                });
            }
            else
            {
                RecordingStoppedInfo?.Invoke($"💾 Înregistrare WAV salvată: {Path.GetFileName(finalPath)}");
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            if (_isRecording && read > 0)
            {
                lock (_recLock)
                {
                    if (_writer != null && _isRecording)
                    {
                        try
                        {
                            if (_clampBuf.Length < read) _clampBuf = new float[read];
                            for (int i = 0; i < read; i++)
                            {
                                float s = buffer[offset + i];
                                if (s > 1f) s = 1f;
                                else if (s < -1f) s = -1f;
                                _clampBuf[i] = s;
                            }
                            _writer.WriteSamples(_clampBuf, 0, read);
                        }
                        catch (Exception ex)
                        {
                            App.LogCrash("RecordingTap.Write", ex);
                            StopInternal(true);
                        }
                    }
                }
            }
            return read;
        }
    }

    public class PersistentDeviceBus : IDisposable
    {
        public string DeviceKey { get; }
        public WaveFormat MixFormat { get; }
        private readonly MMDevice _device;
        private readonly WasapiOut _output;
        private readonly MixingSampleProvider _mixer;
        private readonly AutoGainLimiterSampleProvider _masterAgc;
        internal readonly RecordingTapSampleProvider Recorder;
        private readonly object _busLock = new object();
        private bool _disposed;

        public PersistentDeviceBus(string key, MMDevice device)
        {
            DeviceKey = key;
            _device = device;
            int sr = 48000;
            try { sr = device.AudioClient.MixFormat.SampleRate; } catch { }
            MixFormat = WaveFormat.CreateIeeeFloatWaveFormat(sr, 2);

            _mixer = new MixingSampleProvider(MixFormat) { ReadFully = true };
            _masterAgc = new AutoGainLimiterSampleProvider(_mixer);
            Recorder = new RecordingTapSampleProvider(_masterAgc);

            _output = new WasapiOut(device, AudioClientShareMode.Shared, true, 80);
            _output.Init(Recorder);
            _output.Play();
        }

        public void SetAgcEnabled(bool enabled) => _masterAgc.Enabled = enabled;

        public void AddInput(ISampleProvider input)
        {
            if (input == null) return;
            lock (_busLock)
            {
                if (_disposed) return;
                _mixer.AddMixerInput(input);
                if (_output.PlaybackState != PlaybackState.Playing)
                {
                    try { _output.Play(); } catch { }
                }
            }
        }

        public void RemoveInput(ISampleProvider input)
        {
            if (input == null) return;
            lock (_busLock)
            {
                if (_disposed) return;
                try { _mixer.RemoveMixerInput(input); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_busLock)
            {
                if (_disposed) return;
                _disposed = true;
                try { Recorder.Stop(); } catch { }
                try { _mixer.RemoveAllMixerInputs(); } catch { }
                try { _output?.Stop(); } catch { }
                try { _output?.Dispose(); } catch { }
                try { _device?.Dispose(); } catch { }
            }
        }
    }

    public static class AudioMixerBusManager
    {
        private static readonly object _mgrLock = new object();
        private static readonly Dictionary<string, PersistentDeviceBus> _buses = new Dictionary<string, PersistentDeviceBus>(StringComparer.OrdinalIgnoreCase);
        private static bool _masterAgcEnabled;
        private static string _masterDeviceKey = "";
        private static PersistentDeviceBus _recordingBus;

        public static event Action<string> RecordingInfo;

        public static bool IsRecording => _recordingBus != null && _recordingBus.Recorder.IsRecording;
        public static TimeSpan RecordingElapsed => IsRecording ? (DateTime.UtcNow - _recordingBus.Recorder.StartedUtc) : TimeSpan.Zero;

        public static PersistentDeviceBus GetOrCreateBus(string requestedId, string masterDeviceId)
        {
            var dev = NativeAudioDeviceManager.ResolveOutputDevice(requestedId, masterDeviceId);
            if (dev == null) return null;
            string key = dev.ID ?? "DEFAULT";

            lock (_mgrLock)
            {
                if (_buses.TryGetValue(key, out var existing))
                {
                    dev.Dispose();
                    if (NativeAudioDeviceManager.IsMasterDevice(requestedId, masterDeviceId))
                    {
                        _masterDeviceKey = key;
                        existing.SetAgcEnabled(_masterAgcEnabled);
                    }
                    return existing;
                }

                var bus = new PersistentDeviceBus(key, dev);
                bus.Recorder.RecordingStoppedInfo += msg => RecordingInfo?.Invoke(msg);
                if (NativeAudioDeviceManager.IsMasterDevice(requestedId, masterDeviceId))
                {
                    _masterDeviceKey = key;
                    bus.SetAgcEnabled(_masterAgcEnabled);
                }
                _buses[key] = bus;
                return bus;
            }
        }

        public static void SetMasterAgc(bool enabled, string masterDeviceId)
        {
            lock (_mgrLock)
            {
                _masterAgcEnabled = enabled;
                if (!string.IsNullOrEmpty(masterDeviceId))
                {
                    if (!string.IsNullOrEmpty(_masterDeviceKey) && _masterDeviceKey != masterDeviceId && _buses.TryGetValue(_masterDeviceKey, out var oldMb))
                        oldMb.SetAgcEnabled(false);
                    _masterDeviceKey = masterDeviceId;
                }
                if (!string.IsNullOrEmpty(_masterDeviceKey) && _buses.TryGetValue(_masterDeviceKey, out var mb))
                    mb.SetAgcEnabled(enabled);
            }
        }

        public static bool StartMasterRecording(string masterDeviceId, string filePath, bool mp3)
        {
            var bus = GetOrCreateBus("", masterDeviceId);
            if (bus == null) return false;
            lock (_mgrLock)
            {
                if (IsRecording) return false;
                if (bus.Recorder.Start(filePath, mp3))
                {
                    _recordingBus = bus;
                    return true;
                }
                return false;
            }
        }

        public static void StopMasterRecording()
        {
            PersistentDeviceBus bus;
            lock (_mgrLock)
            {
                bus = _recordingBus;
                _recordingBus = null;
            }
            bus?.Recorder.Stop();
        }

        public static void DisposeAll()
        {
            StopMasterRecording();
            lock (_mgrLock)
            {
                foreach (var b in _buses.Values)
                {
                    try { b.Dispose(); } catch { }
                }
                _buses.Clear();
            }
        }
    }
}
