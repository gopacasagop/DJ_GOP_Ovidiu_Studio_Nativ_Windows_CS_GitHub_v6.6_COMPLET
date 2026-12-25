#nullable enable
using System;
using System.Drawing;
using System.Windows.Forms;

namespace DJGopMixer.Controls
{
    public class StudioVuMeter : Control
    {
        private float _level;
        private float _peak;
        private int _peakHoldTicks;
        private int _lastLitCount = -1;
        private int _lastPeakIdx = -2;
        private int _styleIndex;
        public string ChannelLabel { get; set; } = "L";

        public int StyleIndex
        {
            get => _styleIndex;
            set
            {
                int v = Math.Clamp(value, 0, 5);
                if (v != _styleIndex) { _styleIndex = v; Invalidate(); }
            }
        }

        private const int SegmentCount = 30;
        private static readonly Brush BgBrush = new SolidBrush(Color.FromArgb(8, 11, 18));
        private static readonly Pen BorderPen = new Pen(Color.FromArgb(35, 48, 68));
        private static readonly Brush PeakBrush = Brushes.White;
        private static readonly Brush TextBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
        private static readonly Font LabelFont = new Font("Segoe UI", 6.5f, FontStyle.Bold);
        private static readonly StringFormat CenterSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        // Pre-cached palettes: [palette, segment]
        // 0: Green 60 / Yellow 20 / Orange 10 / Red 10
        // 1: Blue 60 / Yellow 20 / Orange 10 / Red 10
        // 2: Cyber Blue -> Pink -> Red
        private static readonly Brush[,] OnBrushes = new Brush[3, SegmentCount];
        private static readonly Brush[,] OffBrushes = new Brush[3, SegmentCount];

        static StudioVuMeter()
        {
            var gOn = new SolidBrush(Color.FromArgb(34, 197, 94));
            var bOn = new SolidBrush(Color.FromArgb(37, 150, 255));
            var yOn = new SolidBrush(Color.FromArgb(234, 179, 8));
            var oOn = new SolidBrush(Color.FromArgb(249, 115, 22));
            var pOn = new SolidBrush(Color.FromArgb(236, 72, 153));
            var rOn = new SolidBrush(Color.FromArgb(239, 68, 68));

            var gOff = new SolidBrush(Color.FromArgb(12, 36, 20));
            var bOff = new SolidBrush(Color.FromArgb(12, 28, 52));
            var yOff = new SolidBrush(Color.FromArgb(40, 32, 10));
            var oOff = new SolidBrush(Color.FromArgb(44, 22, 10));
            var pOff = new SolidBrush(Color.FromArgb(46, 16, 36));
            var rOff = new SolidBrush(Color.FromArgb(46, 14, 14));

            for (int i = 0; i < SegmentCount; i++)
            {
                float ratio = (i + 1) / (float)SegmentCount;

                // 0: Classic Green
                if (ratio <= 0.60f) { OnBrushes[0, i] = gOn; OffBrushes[0, i] = gOff; }
                else if (ratio <= 0.80f) { OnBrushes[0, i] = yOn; OffBrushes[0, i] = yOff; }
                else if (ratio <= 0.90f) { OnBrushes[0, i] = oOn; OffBrushes[0, i] = oOff; }
                else { OnBrushes[0, i] = rOn; OffBrushes[0, i] = rOff; }

                // 1: Classic Blue
                if (ratio <= 0.60f) { OnBrushes[1, i] = bOn; OffBrushes[1, i] = bOff; }
                else if (ratio <= 0.80f) { OnBrushes[1, i] = yOn; OffBrushes[1, i] = yOff; }
                else if (ratio <= 0.90f) { OnBrushes[1, i] = oOn; OffBrushes[1, i] = oOff; }
                else { OnBrushes[1, i] = rOn; OffBrushes[1, i] = rOff; }

                // 2: Cyber Blue -> Pink -> Red
                if (ratio <= 0.55f) { OnBrushes[2, i] = bOn; OffBrushes[2, i] = bOff; }
                else if (ratio <= 0.85f) { OnBrushes[2, i] = pOn; OffBrushes[2, i] = pOff; }
                else { OnBrushes[2, i] = rOn; OffBrushes[2, i] = rOff; }
            }
        }

        public StudioVuMeter()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Width = 14;
            Height = 140;
        }

        public void SetLevel(float rawPeak)
        {
            float perceptual = rawPeak > 0.0005f ? MathF.Pow(Math.Clamp(rawPeak, 0f, 1f), 0.55f) : 0f;

            if (perceptual >= _level)
                _level = perceptual;
            else
                _level = MathF.Max(perceptual, _level - 0.055f);

            if (_level >= _peak)
            {
                _peak = _level;
                _peakHoldTicks = 18;
            }
            else if (_peakHoldTicks > 0)
            {
                _peakHoldTicks--;
            }
            else
            {
                _peak = MathF.Max(0f, _peak - 0.028f);
            }

            int litCount = (int)(_level * SegmentCount + 0.001f);
            int peakIdx = _peak > 0.02f ? (int)MathF.Floor(_peak * SegmentCount) - 1 : -2;

            if (litCount != _lastLitCount || peakIdx != _lastPeakIdx)
            {
                _lastLitCount = litCount;
                _lastPeakIdx = peakIdx;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = Width;
            int h = Height;
            g.FillRectangle(BgBrush, 0, 0, w, h);
            g.DrawRectangle(BorderPen, 0, 0, w - 1, h - 1);

            int padTop = 3;
            int padBottom = 13;
            int availH = Math.Max(10, h - padTop - padBottom);
            float step = availH / (float)SegmentCount;
            bool continuous = (_styleIndex == 2 || _styleIndex == 3 || _styleIndex == 5);
            float segH = continuous ? step + 0.6f : MathF.Max(1f, step - 1f);
            int innerW = Math.Max(1, w - 4);

            int pal = _styleIndex switch
            {
                0 or 2 => 0,
                1 or 3 => 1,
                _ => 2
            };

            int litCount = _lastLitCount < 0 ? 0 : _lastLitCount;
            int peakIdx = _lastPeakIdx;

            for (int i = 0; i < SegmentCount; i++)
            {
                float y = padTop + availH - (i + 1) * step;
                if (continuous && i >= litCount && i != peakIdx) continue;
                Brush b = (i == peakIdx) ? PeakBrush : (i < litCount ? OnBrushes[pal, i] : OffBrushes[pal, i]);
                g.FillRectangle(b, 2, y, innerW, segH);
            }

            g.DrawString(ChannelLabel, LabelFont, TextBrush, new RectangleF(0, h - 12, w, 11), CenterSf);
        }
    }
}
