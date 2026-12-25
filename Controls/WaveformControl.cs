using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Wave;

namespace DjGopStudio.Controls
{
    public class WaveformControl : FrameworkElement
    {
        private float[] _peaks;
        private double _progress;
        private double?[] _cueFractions = new double?[4];
        private long _loadGen;
        private Brush _playedBrush = new SolidColorBrush(Color.FromRgb(34, 211, 238));
        private Brush _unplayedBrush = new SolidColorBrush(Color.FromArgb(110, 100, 116, 139));
        private readonly Brush _bgBrush = new SolidColorBrush(Color.FromRgb(2, 6, 23));
        private readonly Pen _playheadPen = new Pen(Brushes.White, 1.5);
        private readonly Pen _cuePen = new Pen(new SolidColorBrush(Color.FromRgb(251, 191, 36)), 1.5);

        public event Action<double> SeekRequested;

        public WaveformControl()
        {
            _bgBrush.Freeze();
            _unplayedBrush.Freeze();
            _playheadPen.Freeze();
            _cuePen.Freeze();
            Cursor = Cursors.Hand;
            ClipToBounds = true;
            MouseLeftButtonDown += (s, e) =>
            {
                if (ActualWidth > 4)
                {
                    double frac = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0.0, 1.0);
                    SeekRequested?.Invoke(frac);
                }
            };
        }

        public void SetAccent(Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            _playedBrush = b;
            InvalidateVisual();
        }

        public void SetProgress(double fraction)
        {
            double next = Math.Clamp(fraction, 0.0, 1.0);
            if (Math.Abs(next - _progress) > 0.001)
            {
                _progress = next;
                InvalidateVisual();
            }
        }

        public void SetHotCues(double?[] cueSeconds, double totalSeconds)
        {
            for (int i = 0; i < 4; i++)
            {
                if (cueSeconds != null && i < cueSeconds.Length && cueSeconds[i].HasValue && totalSeconds > 0)
                    _cueFractions[i] = Math.Clamp(cueSeconds[i].Value / totalSeconds, 0.0, 1.0);
                else
                    _cueFractions[i] = null;
            }
            InvalidateVisual();
        }

        public void Clear()
        {
            _loadGen++;
            _peaks = null;
            _progress = 0;
            Array.Clear(_cueFractions, 0, 4);
            InvalidateVisual();
        }

        public void LoadFileAsync(string filePath)
        {
            long gen = ++_loadGen;
            _peaks = null;
            _progress = 0;
            InvalidateVisual();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;

            Task.Run(() =>
            {
                try
                {
                    const int bins = 180;
                    float[] peaks = new float[bins];
                    bool hasData = false;

                    static bool ExtractPeaks(WaveStream ws, ISampleProvider sp, float[] dest, int binCount, Func<bool> cancelled)
                    {
                        long totalBytes = ws.Length;
                        if (totalBytes <= 0) return false;
                        int ch = Math.Max(1, sp.WaveFormat.Channels);
                        int blockAlign = Math.Max(1, ws.WaveFormat.BlockAlign);
                        long totalFrames = totalBytes / blockAlign;
                        long stepFrames = Math.Max(1, totalFrames / binCount);
                        float[] buf = new float[2048 * ch];
                        bool any = false;

                        for (int b = 0; b < binCount; b++)
                        {
                            if (cancelled()) return false;
                            try
                            {
                                long targetPos = b * stepFrames * blockAlign;
                                if (targetPos >= totalBytes) break;
                                ws.Position = targetPos;
                                int read = sp.Read(buf, 0, buf.Length);
                                if (read <= 0) continue;
                                double sumSq = 0;
                                float pk = 0f;
                                int valid = 0;
                                for (int i = 0; i < read; i++)
                                {
                                    float s = buf[i];
                                    if (float.IsNaN(s) || float.IsInfinity(s)) continue;
                                    float a = Math.Abs(s);
                                    if (a > 1.5f) a = 1.5f;
                                    sumSq += a * a;
                                    if (a > pk) pk = a;
                                    valid++;
                                }
                                if (valid > 0)
                                {
                                    float rms = (float)Math.Sqrt(sumSq / valid);
                                    float v = rms * 0.65f + pk * 0.35f;
                                    dest[b] = v;
                                    if (v > 0.0005f) any = true;
                                }
                            }
                            catch { continue; }
                        }
                        return any;
                    }

                    try
                    {
                        using var afr = new AudioFileReader(filePath);
                        hasData = ExtractPeaks(afr, afr, peaks, bins, () => gen != _loadGen);
                    }
                    catch { hasData = false; }

                    if (!hasData && gen == _loadGen)
                    {
                        Array.Clear(peaks, 0, bins);
                        try
                        {
                            using var mfr = new MediaFoundationReader(filePath);
                            hasData = ExtractPeaks(mfr, mfr.ToSampleProvider(), peaks, bins, () => gen != _loadGen);
                        }
                        catch { hasData = false; }
                    }

                    if (!hasData || gen != _loadGen) return;

                    // Normalize using 95th percentile so a single spike never flattens the whole track
                    var sorted = new float[bins];
                    Array.Copy(peaks, sorted, bins);
                    Array.Sort(sorted);
                    float refMax = sorted[(int)(bins * 0.95)];
                    if (refMax < 0.005f) refMax = sorted[bins - 1];
                    if (refMax < 0.0001f) refMax = 1f;

                    for (int b = 0; b < bins; b++)
                    {
                        float norm = Math.Clamp(peaks[b] / refMax, 0f, 1f);
                        peaks[b] = 0.14f + 0.86f * (float)Math.Pow(norm, 0.78);
                    }

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (gen != _loadGen) return;
                        _peaks = peaks;
                        InvalidateVisual();
                    }));
                }
                catch { }
            });
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 2 || h <= 2) return;

            dc.DrawRectangle(_bgBrush, null, new Rect(0, 0, w, h));
            double mid = h * 0.5;

            if (_peaks != null && _peaks.Length > 0)
            {
                int n = _peaks.Length;
                double step = w / n;
                double barW = Math.Max(1.0, step - 0.8);
                int split = (int)(_progress * n);

                for (int i = 0; i < n; i++)
                {
                    double amp = Math.Max(0.10, _peaks[i]) * (h * 0.46);
                    dc.DrawRectangle(i <= split ? _playedBrush : _unplayedBrush, null, new Rect(i * step, mid - amp, barW, amp * 2));
                }
            }
            else
            {
                dc.DrawRectangle(_unplayedBrush, null, new Rect(0, mid - 0.5, w, 1));
            }

            // Hot Cue markers
            for (int i = 0; i < 4; i++)
            {
                if (_cueFractions[i].HasValue)
                {
                    double cx = _cueFractions[i].Value * w;
                    dc.DrawLine(_cuePen, new Point(cx, 0), new Point(cx, h));
                }
            }

            // Playhead
            double px = _progress * w;
            dc.DrawLine(_playheadPen, new Point(px, 0), new Point(px, h));
        }
    }
}
