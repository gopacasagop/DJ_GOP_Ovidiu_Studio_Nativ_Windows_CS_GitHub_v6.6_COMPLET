#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using DJGopMixer.Models;

namespace DJGopMixer.Controls
{
    public class StudioFader : Control
    {
        private float _value = 1.0f;
        private bool _dragging;
        public event EventHandler<float>? ValueChanged;
        public Color AccentColor { get; set; } = Color.FromArgb(34, 211, 238);

        private static readonly Pen TickPen = new Pen(Color.FromArgb(65, 82, 108), 1);
        private static readonly Brush SlotBrush = new SolidBrush(Color.FromArgb(6, 9, 15));
        private static readonly Pen SlotBorder = new Pen(Color.FromArgb(40, 52, 72));
        private static readonly Pen CapPenOn = new Pen(Color.FromArgb(148, 163, 184));
        private static readonly Pen CapPenOff = new Pen(Color.FromArgb(55, 65, 81));
        private static readonly Brush CapBrushOn = new SolidBrush(Color.FromArgb(58, 72, 92));
        private static readonly Brush CapBrushOff = new SolidBrush(Color.FromArgb(30, 38, 50));

        public float Value
        {
            get => _value;
            set
            {
                float clamped = Math.Clamp(value, 0f, 1f);
                if (MathF.Abs(clamped - _value) > 0.0005f)
                {
                    _value = clamped;
                    Invalidate();
                }
            }
        }

        public StudioFader()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Width = 36;
            Height = 140;
            Cursor = Cursors.Hand;
        }

        private float YToValue(int y)
        {
            int capH = 20;
            int top = capH / 2 + 4;
            int bottom = Height - capH / 2 - 13;
            int span = Math.Max(1, bottom - top);
            return Math.Clamp(1f - (y - top) / (float)span, 0f, 1f);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left)
            {
                _dragging = true;
                SetFromUser(YToValue(e.Y));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && Enabled) SetFromUser(YToValue(e.Y));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled) return;
            SetFromUser(_value + (e.Delta > 0 ? 0.03f : -0.03f));
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            if (Enabled) SetFromUser(1.0f);
        }

        private void SetFromUser(float v)
        {
            v = Math.Clamp(v, 0f, 1f);
            if (MathF.Abs(v - _value) > 0.0005f)
            {
                _value = v;
                Invalidate();
                ValueChanged?.Invoke(this, _value);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Color.FromArgb(14, 19, 30));

            int capH = 20;
            int capW = 26;
            int top = capH / 2 + 4;
            int bottom = Height - capH / 2 - 13;
            int span = Math.Max(1, bottom - top);
            int cx = Width / 2;

            for (int i = 0; i <= 10; i++)
            {
                int ty = top + (int)(span * (i / 10f));
                int len = (i % 2 == 0) ? 7 : 4;
                g.DrawLine(TickPen, cx - 5 - len, ty, cx - 5, ty);
                g.DrawLine(TickPen, cx + 5, ty, cx + 5 + len, ty);
            }

            var slotRect = new Rectangle(cx - 3, top - 2, 6, span + 4);
            g.FillRectangle(SlotBrush, slotRect);
            g.DrawRectangle(SlotBorder, slotRect);

            int capY = top + (int)(span * (1f - _value));

            var capRect = new Rectangle(cx - capW / 2, capY - capH / 2, capW, capH);
            g.FillRectangle(Enabled ? CapBrushOn : CapBrushOff, capRect);
            g.DrawRectangle(Enabled ? CapPenOn : CapPenOff, capRect);

            using var linePen = new Pen(Enabled ? Color.FromArgb(226, 232, 240) : Color.FromArgb(75, 85, 99), 2);
            g.DrawLine(linePen, capRect.Left + 3, capY, capRect.Right - 3, capY);
        }
    }

    /// <summary>
    /// Compact horizontal Balance slider (-1.0 L to +1.0 R). Double-click resets to center.
    /// </summary>
    public class StudioBalanceSlider : Control
    {
        private float _value; // -1..+1
        private bool _dragging;
        public event EventHandler<float>? ValueChanged;
        public Color AccentColor { get; set; } = Color.FromArgb(34, 211, 238);

        private static readonly Brush SlotBrush = new SolidBrush(Color.FromArgb(8, 12, 20));
        private static readonly Pen CenterPen = new Pen(Color.FromArgb(100, 116, 139));
        private static readonly Font TinyFont = new Font("Consolas", 6.2f, FontStyle.Bold);
        private static readonly Brush TextBrush = new SolidBrush(Color.FromArgb(148, 163, 184));

        public float Value
        {
            get => _value;
            set
            {
                float c = Math.Clamp(value, -1f, 1f);
                if (MathF.Abs(c - _value) > 0.005f) { _value = c; Invalidate(); }
            }
        }

        public StudioBalanceSlider()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Height = 16;
            Cursor = Cursors.Hand;
        }

        private float XToVal(int x)
        {
            int left = 12;
            int right = Width - 12;
            float t = Math.Clamp((x - left) / (float)Math.Max(1, right - left), 0f, 1f);
            float v = t * 2f - 1f;
            return MathF.Abs(v) < 0.08f ? 0f : v; // snap to center
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left) { _dragging = true; SetFromUser(XToVal(e.X)); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && Enabled) SetFromUser(XToVal(e.X));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            if (Enabled) SetFromUser(0f);
        }

        private void SetFromUser(float v)
        {
            if (MathF.Abs(v - _value) > 0.005f)
            {
                _value = v;
                Invalidate();
                ValueChanged?.Invoke(this, _value);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Color.FromArgb(20, 27, 42));

            int left = 12;
            int right = Width - 12;
            int cy = Height / 2;
            int mid = (left + right) / 2;

            g.DrawString("L", TinyFont, TextBrush, 1, cy - 5);
            g.DrawString("R", TinyFont, TextBrush, Width - 10, cy - 5);

            g.FillRectangle(SlotBrush, left, cy - 2, Math.Max(1, right - left), 4);
            g.DrawLine(CenterPen, mid, cy - 5, mid, cy + 5);

            int thumbX = left + (int)(((_value + 1f) * 0.5f) * (right - left));
            using var b = new SolidBrush(Enabled ? AccentColor : Color.Gray);
            g.FillRectangle(b, thumbX - 3, cy - 5, 6, 10);
        }
    }

    /// <summary>
    /// Smooth horizontal Crossfader (0.0 = A 100%, 1.0 = B 100%). Double-click centers to 50/50.
    /// </summary>
    public class StudioCrossfader : Control
    {
        private float _value; // 0..1
        private bool _dragging;
        public event EventHandler<float>? ValueChanged;
        public event EventHandler? UserInteractionStarted;

        private static readonly Brush SlotBrush = new SolidBrush(Color.FromArgb(6, 9, 15));
        private static readonly Pen SlotBorder = new Pen(Color.FromArgb(45, 58, 82));
        private static readonly Pen TickPen = new Pen(Color.FromArgb(71, 85, 105));
        public Color ColorA { get; private set; } = Color.FromArgb(14, 165, 233);
        public Color ColorB { get; private set; } = Color.FromArgb(249, 115, 22);

        public void SetColors(Color a, Color b)
        {
            if (a != ColorA || b != ColorB)
            {
                ColorA = a;
                ColorB = b;
                Invalidate();
            }
        }

        public float Value
        {
            get => _value;
            set
            {
                float c = Math.Clamp(value, 0f, 1f);
                if (MathF.Abs(c - _value) > 0.0005f) { _value = c; Invalidate(); }
            }
        }

        public StudioCrossfader()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Height = 24;
            Cursor = Cursors.Hand;
        }

        private float XToVal(int x)
        {
            int pad = 12;
            int span = Math.Max(1, Width - pad * 2);
            return Math.Clamp((x - pad) / (float)span, 0f, 1f);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left)
            {
                UserInteractionStarted?.Invoke(this, EventArgs.Empty);
                _dragging = true;
                SetFromUser(XToVal(e.X));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && Enabled) SetFromUser(XToVal(e.X));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            if (Enabled)
            {
                UserInteractionStarted?.Invoke(this, EventArgs.Empty);
                SetFromUser(0.5f);
            }
        }

        private void SetFromUser(float v)
        {
            v = Math.Clamp(v, 0f, 1f);
            if (MathF.Abs(v - _value) > 0.0005f)
            {
                _value = v;
                Invalidate();
                ValueChanged?.Invoke(this, _value);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Color.FromArgb(14, 18, 30));

            int pad = 12;
            int span = Math.Max(1, Width - pad * 2);
            int cy = Height / 2;
            int mid = pad + span / 2;

            for (int i = 0; i <= 10; i++)
            {
                int tx = pad + (int)(span * (i / 10f));
                int len = (i == 0 || i == 5 || i == 10) ? 7 : 4;
                g.DrawLine(TickPen, tx, cy - 3 - len, tx, cy - 3);
                g.DrawLine(TickPen, tx, cy + 3, tx, cy + 3 + len);
            }

            g.FillRectangle(SlotBrush, pad, cy - 3, span, 6);
            g.DrawRectangle(SlotBorder, pad, cy - 3, span, 6);

            int thumbX = pad + (int)(span * _value);
            Color curCap = MixerThemes.Blend(ColorA, ColorB, _value);
            using (var fillA = new SolidBrush(ColorA))
            using (var fillB = new SolidBrush(ColorB))
            using (var capBrush = new SolidBrush(curCap))
            using (var capBorder = new Pen(MixerThemes.ContrastText(curCap), 1.2f))
            using (var capLine = new Pen(MixerThemes.ContrastText(curCap), 2f))
            {
                if (thumbX > pad)
                    g.FillRectangle(fillA, pad + 1, cy - 2, Math.Max(0, thumbX - pad - 1), 4);
                if (thumbX < pad + span)
                    g.FillRectangle(fillB, thumbX, cy - 2, Math.Max(0, pad + span - thumbX), 4);

                var cap = new Rectangle(thumbX - 7, cy - 9, 14, 18);
                g.FillRectangle(capBrush, cap);
                g.DrawRectangle(capBorder, cap);
                g.DrawLine(capLine, thumbX, cap.Top + 2, thumbX, cap.Bottom - 2);
            }
        }
    }

}
