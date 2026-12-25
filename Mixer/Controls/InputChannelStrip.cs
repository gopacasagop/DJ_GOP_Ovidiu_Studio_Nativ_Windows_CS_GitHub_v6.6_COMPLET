#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DJGopMixer.Audio;
using DJGopMixer.Forms;
using DJGopMixer.Models;

namespace DJGopMixer.Controls
{
    public class InputChannelStrip : Panel
    {
        private readonly AudioEngine _engine;
        public AudioDeviceInfo Device { get; }
        private readonly List<AudioDeviceInfo> _availableOutputs;
        private readonly InputCardSettings _cfg;
        public event Action<string, string>? StripDropped;
        public event Action? PflStateChanged;

        private readonly Panel _header;
        private readonly Panel _topCtrl;
        private readonly Panel _botCtrl;
        private readonly Panel _meterBox;
        private readonly Panel _btnColorSwatch;
        private readonly Label _lblBadge;
        private readonly Label _lblClip;
        private readonly Label _lblName;
        private readonly StudioVuMeter _vuL;
        private readonly StudioVuMeter _vuR;
        private readonly StudioFader _fader;
        private readonly Label _lblVol;
        private readonly Panel _mutePflRow;
        private readonly Button _btnMute;
        private readonly Button _btnPfl;
        private readonly Button _btnRoute;

        private bool _lastMuted;
        private bool _clipped;
        private bool _compact;
        private int _lastGlowStep = -1;
        private ColorTheme _theme;
        private bool _glowEnabled;
        private Point _dragStart;
        private bool _mouseDownHeader;

        private readonly Color _baseCardBg;
        private readonly Color _baseMeterBg;

        public InputChannelStrip(AudioEngine engine, AudioDeviceInfo device, List<AudioDeviceInfo> availableOutputs, ColorTheme theme, int vuStyle, bool glowEnabled)
        {
            _engine = engine;
            Device = device;
            _availableOutputs = availableOutputs;
            _cfg = engine.Settings.GetOrCreateInput(device.Id);
            _theme = engine.Settings.GetEffectiveInputTheme(device.Id);
            _glowEnabled = glowEnabled && device.IsActive;

            _baseCardBg = device.IsActive ? Color.FromArgb(24, 22, 38) : Color.FromArgb(14, 16, 22);
            _baseMeterBg = Color.FromArgb(14, 16, 28);

            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AllowDrop = true;

            Dock = DockStyle.Fill;
            Margin = new Padding(2);
            BackColor = _baseCardBg;
            BorderStyle = BorderStyle.FixedSingle;

            Color accent = device.Category switch
            {
                InputDeviceCategory.Microphone => Color.FromArgb(244, 63, 94),
                InputDeviceCategory.LineInAux => Color.FromArgb(251, 191, 36),
                InputDeviceCategory.StereoMix => Color.FromArgb(168, 85, 247),
                _ => Color.FromArgb(148, 163, 184)
            };

            string badgeText = device.Category switch
            {
                InputDeviceCategory.Microphone => "MIC",
                InputDeviceCategory.LineInAux => "LINE / AUX",
                InputDeviceCategory.StereoMix => "STEREO MIX",
                _ => "INTRARE"
            };

            _header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 44,
                BackColor = Color.FromArgb(12, 14, 24),
                Cursor = Cursors.SizeAll
            };

            _lblBadge = new Label
            {
                Text = badgeText + (device.IsActive ? "" : " (OFF)"),
                Location = new Point(4, 2),
                Size = new Size(80, 13),
                Font = new Font("Consolas", 6.5f, FontStyle.Bold),
                ForeColor = device.IsActive ? accent : Color.FromArgb(100, 116, 139)
            };

            _lblClip = new Label
            {
                Text = "CLIP",
                Size = new Size(28, 12),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Consolas", 5.8f, FontStyle.Bold),
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.FromArgb(71, 85, 105),
                Cursor = Cursors.Hand
            };
            _lblClip.Click += (s, e) => ResetClip();

            _btnColorSwatch = new Panel
            {
                Size = new Size(11, 11),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = _theme.Primary,
                BorderStyle = BorderStyle.FixedSingle,
                Cursor = Cursors.Hand
            };
            new ToolTip().SetToolTip(_btnColorSwatch, "Alege culoarea individuală a acestei intrări");
            _btnColorSwatch.Click += (s, e) => ShowColorPickerMenu();

            _header.Resize += (s, e) =>
            {
                _lblClip.Location = new Point(_header.Width - 31, 2);
                _btnColorSwatch.Location = _compact ? new Point(_header.Width - 14, 3) : new Point(_header.Width - 45, 2);
                if (_compact && _lblName != null) _lblName.Width = Math.Max(20, _header.Width - 18);
            };

            string shortDefault = AudioEngine.ShortenInputName(device.Name, device.Category);
            string displayName = string.IsNullOrWhiteSpace(_cfg.CustomName) ? shortDefault : _cfg.CustomName;
            _lblName = new Label
            {
                Text = displayName,
                Location = new Point(3, 15),
                Size = new Size(120, 27),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Segoe UI", 6.6f, FontStyle.Bold),
                ForeColor = device.IsActive ? Color.White : Color.FromArgb(100, 116, 139),
                Cursor = Cursors.Hand
            };
            new ToolTip().SetToolTip(_lblName, $"{device.Name}\n(Dublu-click: redenumire | Trage de antet: mută ordinea)");
            _lblName.DoubleClick += (s, e) => PromptRename(shortDefault);

            HookDrag(_header);
            HookDrag(_lblBadge);
            HookDrag(_lblName);

            _header.Controls.Add(_lblBadge);
            _header.Controls.Add(_btnColorSwatch);
            _header.Controls.Add(_lblClip);
            _header.Controls.Add(_lblName);

            _topCtrl = new Panel { Dock = DockStyle.Top, Height = 26, Padding = new Padding(3, 2, 3, 2), BackColor = _baseCardBg };
            if (device.Category == InputDeviceCategory.Microphone)
            {
                var btnBoost = new Button
                {
                    Text = device.HasHardwareBoost
                        ? $"HW +{device.HardwareBoostCurrentDb:0}dB"
                        : $"Gain +{_cfg.DigitalBoostDb:0}dB",
                    Dock = DockStyle.Fill,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(65, 22, 36),
                    ForeColor = Color.White,
                    Font = new Font("Consolas", 6.8f, FontStyle.Bold),
                    Enabled = device.IsActive
                };
                btnBoost.Click += (s, e) =>
                {
                    if (device.HasHardwareBoost)
                    {
                        float next = device.HardwareBoostCurrentDb + device.HardwareBoostStepDb;
                        if (next > device.HardwareBoostMaxDb) next = device.HardwareBoostMinDb;
                        if (_engine.SetHardwareBoost(device.Id, next))
                        {
                            device.HardwareBoostCurrentDb = next;
                            btnBoost.Text = $"HW +{next:0}dB";
                        }
                    }
                    else
                    {
                        float next = _cfg.DigitalBoostDb + 5f;
                        if (next > 20f) next = 0f;
                        _engine.SetInputDigitalBoost(device.Id, next);
                        btnBoost.Text = $"Gain +{next:0}dB";
                    }
                };
                _topCtrl.Controls.Add(btnBoost);
            }
            else
            {
                var lblState = new Label
                {
                    Text = device.IsActive ? "● Jack conectat" : "○ Fără jack",
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = new Font("Segoe UI", 6.8f, FontStyle.Italic),
                    ForeColor = device.IsActive ? Color.FromArgb(74, 222, 128) : Color.FromArgb(100, 116, 139)
                };
                _topCtrl.Controls.Add(lblState);
            }

            _botCtrl = new Panel { Dock = DockStyle.Bottom, Height = 70, Padding = new Padding(3, 2, 3, 4), BackColor = _baseCardBg };

            float initVol = device.IsActive ? engine.GetDeviceVolume(device.Id, false) : 0f;
            _lblVol = new Label
            {
                Text = FormatVolDb(initVol, device.IsActive),
                Dock = DockStyle.Top,
                Height = 14,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Consolas", 6.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(203, 213, 225)
            };

            _mutePflRow = new Panel { Dock = DockStyle.Top, Height = 21, BackColor = _baseCardBg };
            _btnMute = new Button
            {
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 6.8f, FontStyle.Bold),
                Enabled = device.IsActive
            };
            _btnMute.Click += (s, e) =>
            {
                bool cur = _engine.GetDeviceMute(device.Id, false);
                _engine.SetDeviceMute(device.Id, false, !cur);
                UpdateMuteStyle(!cur);
            };
            _btnPfl = new Button
            {
                Text = "PFL",
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 6.8f, FontStyle.Bold),
                Enabled = device.IsActive
            };
            _btnPfl.Click += (s, e) =>
            {
                _engine.ToggleInputPfl(device.Id, out string? err);
                if (!string.IsNullOrEmpty(err))
                    MessageBox.Show(FindForm(), err, "PFL / CUE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshPflStyle();
                PflStateChanged?.Invoke();
            };
            _mutePflRow.Controls.Add(_btnMute);
            _mutePflRow.Controls.Add(_btnPfl);
            _mutePflRow.Resize += (s, e) =>
            {
                int w = _mutePflRow.ClientSize.Width;
                int pflW = Math.Clamp(w * 42 / 100, 30, 52);
                _btnMute.SetBounds(0, 0, Math.Max(24, w - pflW - 2), 21);
                _btnPfl.SetBounds(_btnMute.Width + 2, 0, pflW, 21);
            };

            var spacer = new Panel { Dock = DockStyle.Top, Height = 2 };

            _btnRoute = new Button
            {
                Dock = DockStyle.Top,
                Height = 22,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 6.8f, FontStyle.Bold),
                Enabled = device.IsActive
            };
            UpdateRouteBtnText();
            _btnRoute.Click += (s, e) => ShowRouteMenu();

            _botCtrl.Controls.Add(_btnRoute);
            _botCtrl.Controls.Add(spacer);
            _botCtrl.Controls.Add(_mutePflRow);
            _botCtrl.Controls.Add(_lblVol);

            _meterBox = new Panel { Dock = DockStyle.Fill, BackColor = _baseMeterBg };

            _vuL = new StudioVuMeter { ChannelLabel = "L", StyleIndex = vuStyle };
            _vuR = new StudioVuMeter { ChannelLabel = "R", StyleIndex = vuStyle };
            _fader = new StudioFader { Enabled = device.IsActive, Value = initVol };
            _fader.ValueChanged += (s, v) =>
            {
                _lblVol.Text = FormatVolDb(v, true);
                _engine.SetDeviceVolume(device.Id, false, v);
            };

            _meterBox.Controls.Add(_vuL);
            _meterBox.Controls.Add(_fader);
            _meterBox.Controls.Add(_vuR);
            _meterBox.Resize += (s, e) => LayoutMeters();

            Controls.Add(_meterBox);
            Controls.Add(_botCtrl);
            Controls.Add(_topCtrl);
            Controls.Add(_header);

            DragEnter += (s, e) =>
            {
                if (e.Data != null && e.Data.GetDataPresent("IN_STRIP_ID"))
                    e.Effect = DragDropEffects.Move;
            };
            DragDrop += (s, e) =>
            {
                if (e.Data?.GetData("IN_STRIP_ID") is string srcId && srcId != Device.Id)
                    StripDropped?.Invoke(srcId, Device.Id);
            };

            _lastMuted = device.IsActive && engine.GetDeviceMute(device.Id, false);
            UpdateMuteStyle(_lastMuted);
            RefreshPflStyle();
        }

        private void HookDrag(Control c)
        {
            c.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { _mouseDownHeader = true; _dragStart = e.Location; } };
            c.MouseUp += (s, e) => _mouseDownHeader = false;
            c.MouseMove += (s, e) =>
            {
                if (_mouseDownHeader && (Math.Abs(e.X - _dragStart.X) > 6 || Math.Abs(e.Y - _dragStart.Y) > 6))
                {
                    _mouseDownHeader = false;
                    var data = new DataObject("IN_STRIP_ID", Device.Id);
                    DoDragDrop(data, DragDropEffects.Move);
                }
            };
        }

        private static string FormatVolDb(float scalar, bool active)
        {
            if (!active) return "--% | -- dB";
            int pct = (int)Math.Round(scalar * 100);
            if (scalar <= 0.001f) return "0% | -inf dB";
            float db = 20f * MathF.Log10(scalar);
            return $"{pct}% | {db:0.0}dB";
        }

        public void ResetClip()
        {
            _clipped = false;
            _lblClip.BackColor = Color.FromArgb(30, 41, 59);
            _lblClip.ForeColor = Color.FromArgb(71, 85, 105);
        }

        private void PromptRename(string shortDefault)
        {
            using var dlg = new RenameDialog(_cfg.CustomName ?? shortDefault, Device.Name);
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _cfg.CustomName = string.IsNullOrWhiteSpace(dlg.EnteredName) ? null : dlg.EnteredName;
                _lblName.Text = _cfg.CustomName ?? shortDefault;
                _engine.SaveSettings();
            }
        }

        public void SetCompactMode(bool compact)
        {
            if (_compact == compact) return;
            _compact = compact;
            SuspendLayout();
            _header.Height = compact ? 28 : 44;
            _lblBadge.Visible = !compact;
            _lblClip.Visible = !compact;
            _lblName.Location = compact ? new Point(3, 2) : new Point(3, 15);
            _lblName.Size = compact ? new Size(Math.Max(20, _header.Width - 18), 24) : new Size(Math.Max(20, _header.Width - 6), 27);
            _lblName.Font = new Font("Segoe UI", compact ? 5.9f : 6.6f, FontStyle.Bold);
            _btnColorSwatch.Location = compact ? new Point(_header.Width - 14, 3) : new Point(_header.Width - 45, 2);

            _topCtrl.Height = compact ? 23 : 26;
            _botCtrl.Height = compact ? 60 : 70;
            _lblVol.Font = new Font("Consolas", compact ? 6.2f : 6.8f, FontStyle.Bold);
            _lblVol.Height = compact ? 13 : 14;
            _mutePflRow.Height = compact ? 21 : 21;
            _btnMute.Font = new Font("Segoe UI", compact ? 6.0f : 6.8f, FontStyle.Bold);
            _btnPfl.Font = new Font("Segoe UI", compact ? 6.0f : 6.8f, FontStyle.Bold);
            _btnRoute.Height = compact ? 20 : 22;
            _btnRoute.Font = new Font("Segoe UI", compact ? 6.0f : 6.8f, FontStyle.Bold);

            _vuR.Visible = !compact;
            _vuL.ChannelLabel = compact ? "" : "L";
            LayoutMeters();
            ResumeLayout(true);
            PerformLayout();
        }

        private void LayoutMeters()
        {
            int w = _meterBox.ClientSize.Width;
            int h = Math.Max(30, _meterBox.ClientSize.Height - 4);
            if (_compact)
            {
                int vuW = Math.Clamp(w / 5, 7, 11);
                int fadW = Math.Clamp(w / 2, 20, 30);
                int gap = 3;
                int totalW = vuW + fadW + gap;
                int startX = Math.Max(2, (w - totalW) / 2);
                _vuL.SetBounds(startX, 2, vuW, h);
                _fader.SetBounds(startX + vuW + gap, 2, fadW, h);
            }
            else
            {
                int vuW = Math.Clamp(w / 6, 10, 15);
                int fadW = Math.Clamp(w / 3, 24, 38);
                int gap = Math.Clamp((w - vuW * 2 - fadW) / 4, 2, 10);
                int totalW = vuW * 2 + fadW + gap * 2;
                int startX = Math.Max(2, (w - totalW) / 2);

                _vuL.SetBounds(startX, 3, vuW, h);
                _fader.SetBounds(startX + vuW + gap, 3, fadW, h);
                _vuR.SetBounds(startX + vuW + gap + fadW + gap, 3, vuW, h);
            }
        }

        public void SetVuStyle(int styleIndex)
        {
            _vuL.StyleIndex = styleIndex;
            _vuR.StyleIndex = styleIndex;
        }

        public void ApplyTheme(ColorTheme theme, bool glowEnabled)
        {
            _theme = _engine.Settings.GetEffectiveInputTheme(Device.Id);
            _btnColorSwatch.BackColor = _theme.Primary;
            _glowEnabled = glowEnabled && Device.IsActive;
            _lastGlowStep = -1;
            if (!_glowEnabled) ApplyWholeCardGlow(0f);
        }

        private void ShowColorPickerMenu()
        {
            var menu = new ContextMenuStrip { BackColor = Color.FromArgb(18, 24, 38), ForeColor = Color.White };
            var defItem = new ToolStripMenuItem("Implicit (Tema globală)") { Checked = !_cfg.ColorThemeIndex.HasValue };
            defItem.Click += (s, e) => SetIndividualColor(null);
            menu.Items.Add(defItem);
            menu.Items.Add(new ToolStripSeparator());

            for (int i = 0; i < MixerThemes.All.Length; i++)
            {
                int idx = i;
                var t = MixerThemes.All[i];
                var bmp = new Bitmap(12, 12);
                using (var g = Graphics.FromImage(bmp))
                using (var b = new SolidBrush(t.Primary))
                {
                    g.FillRectangle(b, 0, 0, 12, 12);
                    g.DrawRectangle(Pens.White, 0, 0, 11, 11);
                }
                var item = new ToolStripMenuItem(t.Name, bmp) { Checked = _cfg.ColorThemeIndex == idx };
                item.Click += (s, e) => SetIndividualColor(idx);
                menu.Items.Add(item);
            }
            menu.Show(_btnColorSwatch, new Point(0, _btnColorSwatch.Height));
        }

        private void SetIndividualColor(int? index)
        {
            _cfg.ColorThemeIndex = index;
            _engine.SaveSettings();
            _theme = _engine.Settings.GetEffectiveInputTheme(Device.Id);
            _btnColorSwatch.BackColor = _theme.Primary;
            _lastGlowStep = -1;
            if (!_glowEnabled) ApplyWholeCardGlow(0f);
        }

        private static Color Blend(Color a, Color b, float t)
        {
            int r = (int)(a.R + (b.R - a.R) * t);
            int g = (int)(a.G + (b.G - a.G) * t);
            int bl = (int)(a.B + (b.B - a.B) * t);
            return Color.FromArgb(Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(bl, 0, 255));
        }

        private void ApplyWholeCardGlow(float intensity)
        {
            int step = _glowEnabled ? (int)Math.Clamp(intensity * 18f, 0f, 18f) : 0;
            if (step == _lastGlowStep) return;
            _lastGlowStep = step;

            float t = (step / 18f) * 0.62f;
            Color cardCol = t > 0.01f ? Blend(_baseCardBg, _theme.Glow, t) : _baseCardBg;
            Color meterCol = t > 0.01f ? Blend(_baseMeterBg, _theme.Glow, t * 0.85f) : _baseMeterBg;

            BackColor = cardCol;
            _topCtrl.BackColor = cardCol;
            _botCtrl.BackColor = cardCol;
            _mutePflRow.BackColor = cardCol;
            _meterBox.BackColor = meterCol;
        }

        public void UpdateFromSnapshot(in LiveMeterSnapshot snap)
        {
            if (!Device.IsActive) return;
            if (_compact)
                _vuL.SetLevel(MathF.Max(snap.Left, snap.Right));
            else
            {
                _vuL.SetLevel(snap.Left);
                _vuR.SetLevel(snap.Right);
            }

            float peak = MathF.Max(snap.Left, snap.Right);
            if (peak >= 0.99f && !_clipped)
            {
                _clipped = true;
                _lblClip.BackColor = Color.FromArgb(220, 38, 38);
                _lblClip.ForeColor = Color.White;
            }

            float glow = peak > 0.005f ? MathF.Pow(Math.Clamp(peak, 0f, 1f), 0.55f) : 0f;
            ApplyWholeCardGlow(glow);

            if (snap.Muted != _lastMuted)
            {
                _lastMuted = snap.Muted;
                UpdateMuteStyle(snap.Muted);
            }
        }

        private void ShowRouteMenu()
        {
            var menu = new ContextMenuStrip { BackColor = Color.FromArgb(18, 24, 38), ForeColor = Color.White };
            var activeOuts = _availableOutputs.Where(o => o.IsActive).ToList();
            if (activeOuts.Count == 0)
            {
                menu.Items.Add("Nicio placă de ieșire activă").Enabled = false;
            }
            else
            {
                menu.Items.Add(new ToolStripMenuItem("Trimite sunetul către:") { Enabled = false });
                menu.Items.Add(new ToolStripSeparator());
                foreach (var o in activeOuts)
                {
                    var oCfg = _engine.Settings.GetOrCreateOutput(o.Id);
                    string label = string.IsNullOrWhiteSpace(oCfg.CustomName) ? o.Name : oCfg.CustomName;
                    if (o.Id == _engine.Settings.MainOutputDeviceId) label += "  [MASTER]";
                    else if (o.Id == _engine.Settings.CueDeviceId) label += "  [CASTI]";
                    var item = new ToolStripMenuItem(label) { Checked = _cfg.RoutedOutputIds.Contains(o.Id) };
                    string outId = o.Id;
                    item.Click += (s, e) =>
                    {
                        var list = new List<string>(_cfg.RoutedOutputIds);
                        if (list.Contains(outId)) list.Remove(outId);
                        else list.Add(outId);
                        _engine.SetInputRoutes(Device.Id, list);
                        UpdateRouteBtnText();
                    };
                    menu.Items.Add(item);
                }
                menu.Items.Add(new ToolStripSeparator());
                var clear = new ToolStripMenuItem("Oprește toate rutările");
                clear.Click += (s, e) => { _engine.SetInputRoutes(Device.Id, new List<string>()); UpdateRouteBtnText(); };
                menu.Items.Add(clear);
            }
            menu.Show(_btnRoute, new Point(0, _btnRoute.Height));
        }

        private void UpdateRouteBtnText()
        {
            int n = _cfg.RoutedOutputIds.Count;
            _btnRoute.Text = n > 0 ? $"-> Rutat ({n})" : "-> Ruteaza...";
            _btnRoute.BackColor = n > 0 ? Color.FromArgb(126, 34, 206) : Color.FromArgb(30, 41, 59);
        }

        public void RefreshPflStyle()
        {
            bool on = Device.IsActive && _engine.IsInputPflActive(Device.Id);
            _btnPfl.Text = on ? "PFL*" : "PFL";
            _btnPfl.BackColor = on ? Color.FromArgb(245, 158, 11) : Color.FromArgb(30, 41, 59);
            _btnPfl.ForeColor = !Device.IsActive ? Color.Gray : (on ? Color.Black : Color.FromArgb(253, 224, 71));
        }

        private void UpdateMuteStyle(bool muted)
        {
            _btnMute.Text = muted ? "OFF (MUTED)" : "ON";
            _btnMute.BackColor = muted ? Color.FromArgb(185, 28, 28) : Color.FromArgb(22, 101, 52);
        }
    }
}
