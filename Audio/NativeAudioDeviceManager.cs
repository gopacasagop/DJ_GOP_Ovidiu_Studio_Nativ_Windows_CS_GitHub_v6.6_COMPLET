using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using DjGopStudio.Models;

namespace DjGopStudio.Audio
{
    public static class NativeAudioDeviceManager
    {


        public static List<AudioDeviceItem> GetOutputDevices(string defaultLabel = "Implicit Sistem")
        {
            var list = new List<AudioDeviceItem>
            {
                new AudioDeviceItem { Id = "", Name = defaultLabel, IsDefault = true }
            };

            try
            {
                using var enumerator = new MMDeviceEnumerator();
                string sysDefaultId = null;
                try { sysDefaultId = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)?.ID; } catch { }

                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var dev in devices)
                {
                    string prefix = (dev.ID == sysDefaultId) ? "★ " : "🔊 ";
                    list.Add(new AudioDeviceItem
                    {
                        Id = dev.ID,
                        Name = $"{prefix}{dev.FriendlyName}",
                        IsDefault = (dev.ID == sysDefaultId)
                    });
                }
            }
            catch { }
            return list;
        }

        public static MMDevice ResolveOutputDevice(string requestedId, string fallbackMasterId = "")
        {
            using var enumerator = new MMDeviceEnumerator();
            string targetId = !string.IsNullOrEmpty(requestedId) ? requestedId : fallbackMasterId;

            if (!string.IsNullOrEmpty(targetId))
            {
                try
                {
                    var dev = enumerator.GetDevice(targetId);
                    if (dev != null && dev.State == DeviceState.Active)
                        return dev;
                }
                catch { }
            }

            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }

        public static bool IsMasterDevice(string requestedId, string masterDeviceId)
        {
            if (string.IsNullOrEmpty(requestedId)) return true;
            if (!string.IsNullOrEmpty(masterDeviceId)) return requestedId == masterDeviceId;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var sysDef = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return sysDef != null && requestedId == sysDef.ID;
            }
            catch { return true; }
        }

        public static List<ChannelModeItem> GetSupportedChannelModes(string deviceId)
        {
            var result = new List<ChannelModeItem>();
            try
            {
                using var dev = ResolveOutputDevice(deviceId);
                if (dev == null) return result;

                int activeCh = 2;
                int sampleRate = 48000;
                try
                {
                    var mix = dev.AudioClient.MixFormat;
                    activeCh = mix.Channels;
                    sampleRate = mix.SampleRate;
                }
                catch { }

                var candidates = new (int ch, string label)[]
                {
                    (1, "1.0 Mono"),
                    (2, "2.0 Stereo"),
                    (4, "4.0 Quad"),
                    (6, "5.1 Surround"),
                    (8, "7.1 Surround")
                };

                foreach (var (ch, label) in candidates)
                {
                    bool supported = (ch == activeCh);
                    if (!supported)
                    {
                        try
                        {
                            var fmt = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, ch);
                            supported = dev.AudioClient.IsFormatSupported(AudioClientShareMode.Shared, fmt);
                        }
                        catch { }
                    }
                    if (!supported && ch <= activeCh && (ch == 1 || ch == 2))
                        supported = true;

                    if (supported)
                    {
                        result.Add(new ChannelModeItem
                        {
                            Channels = ch,
                            Label = label,
                            IsActiveInWindows = (ch == activeCh)
                        });
                    }
                }

                if (result.Count == 0)
                {
                    result.Add(new ChannelModeItem { Channels = activeCh, Label = $"{activeCh} Canale", IsActiveInWindows = true });
                }
            }
            catch
            {
                result.Add(new ChannelModeItem { Channels = 2, Label = "2.0 Stereo", IsActiveInWindows = true });
            }
            return result;
        }

    }
}
