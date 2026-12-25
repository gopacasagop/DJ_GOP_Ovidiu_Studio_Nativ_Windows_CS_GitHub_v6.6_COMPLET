#nullable enable
using System;
using System.Drawing;
using System.Windows.Forms;
using DJGopMixer.Audio;
using DJGopMixer.Forms;
using DJGopMixer.Models;

namespace DJGopMixer.Controls
{
    public class OutputChannelStrip : Panel
    {
        private readonly AudioEngine _engine;
        public AudioDeviceInfo Device { get; }
        private readonly OutputCardSettings _cfg;
        public event Action<string, string>? StripDropped;
        public event Action? PflStateChanged;
        public event Action? ColorChanged;

        private readonly Panel _header;
        private readonly Panel _topCtrl;
        private readonly Panel _botCtrl;
        private readonly Panel _meterBox;
        private readonly Panel _statusLed;
        private readonly Label _lblIdx;
        private readonly Panel _btnColorSwatch;
        private readonly Label _lblClip;
        private readonly Label _lblName;

        private readonly Button _btnDuckToggle;
        private readonly ComboBox _cmbDuckPct;
        private readonly StudioVuMeter _vuL;
        private readonly StudioVuMeter _vuR;
        private readonly StudioFader _fader;
        private readonly StudioBalanceSlider _balance;
        private readonly Label _lblVol;
        private readonly Panel _mutePflRow;
        private readonly Button _btnMute;
        private readonly Button _btnPfl;
        private readonly Button _btnApps;

        private bool _lastMuted;
        private bool _lastDucked;
        private bool _clipped;
        private bool _compact;
        private int _lastGlowStep = -1;
        private string _lastAppText = "";
        private ColorTheme _theme;
        private bool _glowEnabled;
        private Point _dragStart;
        private bool _mouseDownHeader;

        private readonly Color _baseCardBg;
        private readonly Color _baseMeterBg;

        public OutputChannelStrip(AudioEngine engine, AudioDeviceInfo device, ColorTheme theme, int vuStyle, bool glowEnabled)
        {
            _engine = engine;
            Device = device;
            _cfg = engine.Settings.GetOrCreateOutput(device.Id);
            _theme = engine.Settings.GetEffectiveOutputTheme(device.Id);
            _glowEnabled = glowEnabled && device.IsActive;

            _baseCardBg = device.IsActive ? Color.FromArgb(20, 27, 42) : Color.FromArgb(14, 17, 24);
            _baseMeterBg = Color.FromArgb(14, 19, 30);

            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AllowDrop = true;

            Dock = DockStyle.Fill;
            Margin = new Padding(2);
            BackColor = _baseCardBg;
            BorderStyle = BorderStyle.FixedSingle;

            _header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = device.IsActive
                    ? (device.IsGpuHdmi ? Color.FromArgb(20, 18, 34) : Color.FromArgb(12, 18, 30))
                    : Color.FromArgb(18, 20, 26),
                Cursor = Cursors.SizeAll
            };

            _statusLed = new Panel
            {
                Size = new Size(7, 7),
                Location = new Point(5, 5),
                BackColor = device.IsActive ? Color.FromArgb(34, 197, 94) : Color.FromArgb(100, 116, 139)
            };

            _lblIdx = new Label
            {
                Location = new Point(15, 2),
                Size = new Size(78, 13),
                Font = new Font("Consolas", 6.2f, FontStyle.Bold)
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
            new ToolTip().SetToolTip(_btnColorSwatch, "Alege culoarea individuală a acestei plăci de sunet");
            _btnColorSwatch.Click += (s, e) => ShowColorPickerMenu();

            _header.Resize += (s, e) =>
            {
                _lblClip.Location = new Point(_header.Width - 31, 2);
                _btnColorSwatch.Location = _compact ? new Point(_header.Width - 14, 3) : new Point(_header.Width - 45, 2);
                if (_compact && _lblName != null) _lblName.Width = Math.Max(20, _header.Width - 28);
            };

            string displayName = string.IsNullOrWhiteSpace(_cfg.CustomName) ? device.Name : _cfg.CustomName;
            _lblName = new Label
            {
                Text = displayName,
                Location = new Point(3, 15),
                Size = new Size(120, 29),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Segoe UI", 6.6f, FontStyle.Bold),
                ForeColor = device.IsActive ? Color.White : Color.FromArgb(100, 116, 139),
                Cursor = Cursors.Hand
            };
            new ToolTip().SetToolTip(_lblName, $"{device.Name}\n(Dublu-click: redenumire | Trage de antet: mută ordinea)");
            _lblName.DoubleClick += (s, e) => PromptRename();

            HookDrag(_header);
            HookDrag(_lblIdx);
            HookDrag(_lblName);

            _header.Controls.Add(_statusLed);
            _header.Controls.Add(_lblIdx);
            _header.Controls.Add(_btnColorSwatch);
            _header.Controls.Add(_lblClip);
            _header.Controls.Add(_lblName);

            _topCtrl = new Panel { Dock = DockStyle.Top, Height = 24, Padding = new Padding(3, 2, 3, 2), BackColor = _baseCardBg };

            _btnDuckToggle = MakeBtn("", 0, 2, 50, 20);
            _btnDuckToggle.Enabled = device.IsActive;
            _btnDuckToggle.Click += (s, e) =>
            {
                _cfg.DuckingEnabled = !_cfg.DuckingEnabled;
                StyleDuckBtn();
                _engine.SaveSettings();
            };

            _cmbDuckPct = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.FromArgb(253, 224, 71),
                Font = new Font("Consolas", 6.8f, FontStyle.Bold),
                Enabled = device.IsActive
            };
            int[] pcts = { 5, 10, 15, 20, 25, 30, 35 };
            foreach (int p in pcts) _cmbDuckPct.Items.Add($"{p}%");
            int selIdx = Array.IndexOf(pcts, _cfg.DuckingTargetPercent);
            _cmbDuckPct.SelectedIndex = selIdx >= 0 ? selIdx : 2;
            _cmbDuckPct.SelectedIndexChanged += (s, e) =>
            {
                if (_cmbDuckPct.SelectedIndex >= 0)
                {
                    _cfg.DuckingTargetPercent = pcts[_cmbDuckPct.SelectedIndex];
                    _engine.SaveSettings();
                }
            };

            _topCtrl.Controls.AddRange(new Control[] { _btnDuckToggle, _cmbDuckPct });
            _topCtrl.Resize += (s, e) =>
            {
                int w = _topCtrl.ClientSize.Width - 6;
                int cmbW = Math.Clamp(w / 2 - 4, 38, 48);
                _btnDuckToggle.SetBounds(3, 2, Math.Max(20, w - cmbW - 2), 20);
                _cmbDuckPct.SetBounds(3 + _btnDuckToggle.Width + 2, 2, cmbW, 20);
            };

            _botCtrl = new Panel { Dock = DockStyle.Bottom, Height = 92, Padding = new Padding(3, 2, 3, 4), BackColor = _baseCardBg };

            float initVol = device.IsActive ? engine.GetDeviceVolume(device.Id, true) : 0f;
            _lblVol = new Label
            {
                Text = FormatVolDb(initVol, device.IsActive),
                Dock = DockStyle.Top,
                Height = 14,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Consolas", 6.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(203, 213, 225)
            };

            _balance = new StudioBalanceSlider
            {
                Dock = DockStyle.Top,
                Height = 16,
                Enabled = device.IsActive,
                Value = _cfg.Balance,
                AccentColor = Color.FromArgb(226, 232, 240)
            };
            _balance.ValueChanged += (s, b) =>
            {
                _engine.SetOutputBalance(device.Id, b);
                _engine.SaveSettings();
            };

            _mutePflRow = new Panel { Dock = DockStyle.Top, Height = 21, BackColor = _baseCardBg };
            _btnMute = MakeBtn("MUTE", 0, 0, 50, 21);
            _btnMute.Enabled = device.IsActive;
            _btnMute.Click += (s, e) =>
            {
                bool cur = _engine.GetDeviceMute(device.Id, true);
                _engine.SetDeviceMute(device.Id, true, !cur);
                UpdateMuteStyle(!cur);
            };
            _btnPfl = MakeBtn("PFL", 52, 0, 44, 21);
            _btnPfl.Enabled = device.IsActive;
            _btnPfl.Click += (s, e) =>
            {
                _engine.ToggleOutputPfl(device.Id, out string? err);
                if (!string.IsNullOrEmpty(err))
                    MessageBox.Show(FindForm(), err, "PFL / CUE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshBusRoles();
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

            _btnApps = MakeBtn("Aplicatii (0)", 3, 56, 100, 22);
            _btnApps.Dock = DockStyle.Top;
            _btnApps.Enabled = device.IsActive;
            _btnApps.BackColor = Color.FromArgb(16, 48, 42);
            _btnApps.ForeColor = Color.FromArgb(110, 231, 183);
            _btnApps.Font = new Font("Segoe UI", 6.8f, FontStyle.Bold);
            _btnApps.Click += (s, e) =>
            {
                using var f = new AppSessionsForm(_engine, device.Id, _lblName.Text);
                f.ShowDialog(FindForm());
            };

            _botCtrl.Controls.Add(_btnApps);
            _botCtrl.Controls.Add(spacer);
            _botCtrl.Controls.Add(_mutePflRow);
            _botCtrl.Controls.Add(_balance);
            _botCtrl.Controls.Add(_lblVol);

            _meterBox = new Panel { Dock = DockStyle.Fill, BackColor = _baseMeterBg };

            _vuL = new StudioVuMeter { ChannelLabel = "L", StyleIndex = vuStyle };
            _vuR = new StudioVuMeter { ChannelLabel = "R", StyleIndex = vuStyle };
            _fader = new StudioFader { Enabled = device.IsActive, Value = initVol };
            _fader.ValueChanged += (s, v) =>
            {
                _lblVol.Text = FormatVolDb(v, true);
                _engine.SetDeviceVolume(device.Id, true, v);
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
                if (e.Data != null && e.Data.GetDataPresent("OUT_STRIP_ID"))
                    e.Effect = DragDropEffects.Move;
            };
            DragDrop += (s, e) =>
            {
                if (e.Data?.GetData("OUT_STRIP_ID") is string srcId && srcId != Device.Id)
                    StripDropped?.Invoke(srcId, Device.Id);
            };

            StyleDuckBtn();
            RefreshBusRoles();
            _lastMuted = device.IsActive && engine.GetDeviceMute(device.Id, true);
            UpdateMuteStyle(_lastMuted);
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
                    var data = new DataObject("OUT_STRIP_ID", Device.Id);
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

        private void PromptRename()
        {
            using var dlg = new RenameDialog(_cfg.CustomName ?? Device.Name, Device.Name);
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _cfg.CustomName = string.IsNullOrWhiteSpace(dlg.EnteredName) ? null : dlg.EnteredName;
                _lblName.Text = _cfg.CustomName ?? Device.Name;
                _engine.SaveSettings();
            }
        }

        public void SetCompactMode(bool compact)
        {
            if (_compact == compact) return;
            _compact = compact;
            SuspendLayout();
            _header.Height = compact ? 28 : 46;
            _lblIdx.Visible = !compact;
            _lblClip.Visible = !compact;
            _statusLed.Location = compact ? new Point(3, 4) : new Point(5, 5);
            _lblName.Location = compact ? new Point(12, 2) : new Point(3, 15);
            _lblName.Size = compact ? new Size(Math.Max(20, _header.Width - 28), 24) : new Size(Math.Max(20, _header.Width - 6), 29);
            _lblName.Font = new Font("Segoe UI", compact ? 5.9f : 6.6f, FontStyle.Bold);
            _btnColorSwatch.Location = compact ? new Point(_header.Width - 14, 3) : new Point(_header.Width - 45, 2);

            _topCtrl.Visible = !compact;

            _balance.Visible = !compact;
            _btnApps.Visible = !compact;
            _botCtrl.Height = compact ? 46 : 92;
            _lblVol.Font = new Font("Consolas", compact ? 6.2f : 6.8f, FontStyle.Bold);
            _lblVol.Height = compact ? 13 : 14;
            _mutePflRow.Height = compact ? 21 : 21;
            _btnMute.Font = new Font("Segoe UI", compact ? 6.0f : 6.8f, FontStyle.Bold);
            _btnPfl.Font = new Font("Segoe UI", compact ? 6.0f : 6.8f, FontStyle.Bold);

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
            _theme = _engine.Settings.GetEffectiveOutputTheme(Device.Id);
            _btnColorSwatch.BackColor = _theme.Primary;
            _glowEnabled = glowEnabled && Device.IsActive;
            _lastGlowStep = -1;
            RefreshBusRoles();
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
            _theme = _engine.Settings.GetEffectiveOutputTheme(Device.Id);
            _btnColorSwatch.BackColor = _theme.Primary;
            _lastGlowStep = -1;
            RefreshBusRoles();
            if (!_glowEnabled) ApplyWholeCardGlow(0f);
            ColorChanged?.Invoke();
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

            float t = (step / 18f) * 0.62f; // strong, vivid whole-rectangle glow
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

            if (snap.Ducked != _lastDucked)
            {
                _lastDucked = snap.Ducked;
                _statusLed.BackColor = snap.Ducked ? Color.FromArgb(250, 204, 21) : Color.FromArgb(34, 197, 94);
            }

            if (snap.Ducked || MathF.Abs(snap.EffectiveVolume - _fader.Value) > 0.015f)
            {
                if (snap.EffectiveVolume > 0.0001f || snap.Ducked || snap.Muted)
                {
                    _fader.Value = snap.EffectiveVolume;
                    _lblVol.Text = FormatVolDb(snap.EffectiveVolume, true);
                }
            }

            if (snap.Muted != _lastMuted)
            {
                _lastMuted = snap.Muted;
                UpdateMuteStyle(snap.Muted);
            }

            string appTxt = !string.IsNullOrEmpty(snap.TopAppName)
                ? $"{snap.TopAppName}" + (snap.AppCount > 1 ? $" (+{snap.AppCount - 1})" : "")
                : $"Aplicatii ({snap.AppCount})";

            if (appTxt != _lastAppText)
            {
                _lastAppText = appTxt;
                _btnApps.Text = appTxt;
            }
        }

        public void RefreshBusRoles()
        {
            bool isMain = Device.Id == _engine.Settings.MainOutputDeviceId;
            bool isCue = Device.Id == _engine.Settings.CueDeviceId;
            bool pflOn = _engine.IsOutputPflActive(Device.Id);

            string slotTag = Device.IsGpuHdmi ? $"HDMI {Device.SlotNumber}" : $"PL {Device.SlotNumber}";
            if (!Device.IsActive)
            {
                _lblIdx.Text = $"{slotTag} (OFF)";
                _lblIdx.ForeColor = Color.FromArgb(100, 116, 139);
            }
            else if (isMain)
            {
                _lblIdx.Text = $"{slotTag} [MASTER]";
                _lblIdx.ForeColor = Color.FromArgb(250, 204, 21);
            }
            else if (isCue)
            {
                _lblIdx.Text = $"{slotTag} [CASTI]";
                _lblIdx.ForeColor = Color.FromArgb(244, 114, 182);
            }
            else
            {
                _lblIdx.Text = Device.IsGpuHdmi ? $"HDMI {Device.SlotNumber}" : $"PLACA {Device.SlotNumber}";
                _lblIdx.ForeColor = Device.IsGpuHdmi ? Color.FromArgb(192, 132, 252) : _theme.Primary;
            }

            if (!Device.IsActive)
            {
                _btnPfl.Enabled = false;
                _btnPfl.Text = "PFL";
                _btnPfl.BackColor = Color.FromArgb(30, 41, 59);
                _btnPfl.ForeColor = Color.Gray;
            }
            else if (isCue)
            {
                _btnPfl.Enabled = false;
                _btnPfl.Text = "CASTI";
                _btnPfl.BackColor = Color.FromArgb(131, 24, 67);
                _btnPfl.ForeColor = Color.FromArgb(251, 207, 232);
            }
            else
            {
                _btnPfl.Enabled = true;
                _btnPfl.Text = pflOn ? "PFL*" : "PFL";
                _btnPfl.BackColor = pflOn ? Color.FromArgb(245, 158, 11) : Color.FromArgb(30, 41, 59);
                _btnPfl.ForeColor = pflOn ? Color.Black : Color.FromArgb(253, 224, 71);
            }
        }

        private void StyleDuckBtn()
        {
            _btnDuckToggle.Text = _cfg.DuckingEnabled ? "DK:ON" : "DK:OFF";
            _btnDuckToggle.BackColor = _cfg.DuckingEnabled ? Color.FromArgb(180, 83, 9) : Color.FromArgb(30, 41, 59);
        }

        private void UpdateMuteStyle(bool muted)
        {
            _btnMute.Text = muted ? "MUTED" : "MUTE";
            _btnMute.BackColor = muted ? Color.FromArgb(185, 28, 28) : Color.FromArgb(35, 46, 66);
        }

        private static Button MakeBtn(string text, int x, int y, int w, int h)
        {
            return new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 6.8f, FontStyle.Bold)
            };
        }
    }
}
