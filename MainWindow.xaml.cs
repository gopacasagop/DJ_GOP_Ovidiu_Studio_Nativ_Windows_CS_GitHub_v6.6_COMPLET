using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using DjGopStudio.Audio;
using DjGopStudio.Controls;
using DjGopStudio.Models;

namespace DjGopStudio
{
    public partial class MainWindow : Window
    {
        private static readonly HashSet<string> AudioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".ogg", ".opus", ".m4a", ".aac", ".wma", ".webm", ".aiff", ".aif"
        };

        private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".ico", ".wdp", ".jxr", ".hdp", ".webp", ".heic", ".heif", ".avif"
        };

        private static readonly string[] DefaultPadLabels =
        {
            "Semnal Orar", "Promo Emisie", "Pat Muzical", "Stingher", "Știri Flash", "Meteo/Trafic",
            "Tranziție", "Indicație", "Salut", "Concurs", "Cultură", "Sport",
            "Evenimente", "Parteneri", "Generic Start", "Generic Final", "Alertă", "Dedicații",
            "Intervenție", "Publicitate", "Ora Exactă", "Dedicații Live", "Top Hit", "Închidere"
        };

        private static readonly string[] AllModuleKeys = { "P1", "P2", "Eq", "P3", "Mixer", "Pads", "Playlist" };


        private static Brush FreezeBrush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private readonly string _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DJ GOP Ovidiu Studio Profesional");

        private StudioSettings _settings = new StudioSettings();
        private bool _isInitializing = true;
        private bool _isFullscreen;
        private string _activeTab = "all";
        private string _p3SortBy = "added";
        private string _lastScheduleMinute = "";
        private bool _lastP3PlayingState;
        private readonly Random _rng = new Random();

        private readonly SpectrumAnalyzer _spectrum = new SpectrumAnalyzer();
        private readonly NativeDeckPlayer _p1;
        private readonly NativeDeckPlayer _p2;
        private readonly NativeDeckPlayer _p3;
        private readonly NativeDeckPlayer _cuePlayer = new NativeDeckPlayer();
        private readonly List<NativeDeckPlayer> _activePads = new List<NativeDeckPlayer>();


        private bool _p1StopAfter, _p2StopAfter;
        private double? _p1BaseBpm, _p2BaseBpm;
        private double _p1PitchPct, _p2PitchPct;
        private bool _p1LoopActive, _p2LoopActive;
        private double? _p1LoopIn, _p1LoopOut, _p2LoopIn, _p2LoopOut;
        private DispatcherTimer _p1FadeTimer, _p2FadeTimer;

        private bool _autoMixActive;
        private DispatcherTimer _autoMixTimer;
        private string _p1SingleMixTriggeredFile = "", _p2SingleMixTriggeredFile = "";
        private int _jingleRemainingSec = 300;
        private int _secTickCounter = 0;
        private DateTime? _sleepEndUtc = null;

        private readonly List<TrackItem> _allTracks = new List<TrackItem>();
        private readonly ObservableCollection<TrackItem> _visibleTracks = new ObservableCollection<TrackItem>();
        private readonly List<TrackItem> _jingles = new List<TrackItem>();
        private readonly ObservableCollection<TrackItem> _visibleJingles = new ObservableCollection<TrackItem>();
        private readonly ObservableCollection<BgImageItem> _mainBgItems = new ObservableCollection<BgImageItem>();
        private readonly ObservableCollection<BgImageItem> _p3BgItems = new ObservableCollection<BgImageItem>();
        private int _mainBgRemainingSec = 0;
        private int _p3BgRemainingSec = 0;
        private int _jingleIndex = -1;
        private readonly List<PadItem> _pads = new List<PadItem>();

        private List<AudioDeviceItem> _outputDevices = new List<AudioDeviceItem>();

        private readonly Slider[] _eqSliders = new Slider[10];
        private readonly EqBandMeter[] _eqMeters = new EqBandMeter[10];
        private readonly DispatcherTimer _uiTimer;
        private string _lastWrittenTitle = "";
        private string _cueActivePath = "";
        private bool _updatingEqUi;
        private Point _dragStartPoint;
        private TrackItem _pulsingP1, _pulsingP2, _pulsingP3;
        private Brush _brBorderSubtle, _brBgPanel;
        private DispatcherTimer _saveDebounceTimer;

        private DJGopMixer.Forms.MainForm _mixerWindow;
        private bool _syncingFromMixer;
        private bool _mixerDetached;
        private double _crossfaderPos = 50.0;
        private string _xfInfoText = "Auto-Mix (10s)";
        private Color _p1Accent = Color.FromRgb(34, 211, 238);
        private Color _p2Accent = Color.FromRgb(251, 146, 60);
        private Color _p3Accent = Color.FromRgb(251, 191, 36);
        private Brush _p1PulseBrush = FreezeBrush(34, 211, 238);
        private Brush _p2PulseBrush = FreezeBrush(251, 146, 60);
        private Brush _p3PulseBrush = FreezeBrush(251, 191, 36);
        private Brush _p3IdleBorderBrush = FreezeBrush(251, 191, 36);
        private readonly Dictionary<string, Window> _floatingWindows = new Dictionary<string, Window>();
        private Dictionary<string, (ContentControl slot, UIElement panel, string title)> _detachMap;

        public MainWindow()
        {
            InitializeComponent();
            Directory.CreateDirectory(_appDataDir);
            _brBorderSubtle = (Brush)FindResource("BorderSubtle");
            _brBgPanel = (Brush)FindResource("BgPanel");

            _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _saveDebounceTimer.Tick += (s, ev) => { _saveDebounceTimer.Stop(); SaveSettingsNow(true); };

            _p1 = new NativeDeckPlayer(_spectrum);
            _p2 = new NativeDeckPlayer(_spectrum);
            _p3 = new NativeDeckPlayer(_spectrum);
            MainLightOrgan.Analyzer = _spectrum;
            WfP1.SetAccent(Color.FromRgb(34, 211, 238));
            WfP2.SetAccent(Color.FromRgb(251, 146, 60));
            WfP1.SeekRequested += frac => _p1.Seek(frac);
            WfP2.SeekRequested += frac => _p2.Seek(frac);
            AudioMixerBusManager.RecordingInfo += msg => Dispatcher.BeginInvoke(new Action(() => { SetStatus(msg); UpdateRecUi(); }));

            // Populate all 15 organ modes into both main organ and independent EQ selector
            foreach (var name in OrganBrushes.ModeNames)
            {
                CmbOrganMode.Items.Add(name);
                CmbEqOrganMode.Items.Add(name);
            }

            _detachMap = new Dictionary<string, (ContentControl, UIElement, string)>
            {
                ["Organ"] = (SlotOrgan, OrganPanel, "🌈 Orgă de Lumini"),
                ["P1"] = (SlotP1, CardP1, "P1 — Player 1"),
                ["P2"] = (SlotP2, CardP2, "P2 — Player 2"),
                ["Eq"] = (SlotEq, EqPanel, "🎚️ Equalizer 10 Benzi"),
                ["P3"] = (SlotP3, P3Panel, "⚡ P3 Jingles"),
                ["Mixer"] = (SlotMixer, MixerPanel, "🎛️ Mixer Digital Profesional"),
                ["Pads"] = (SlotPads, PadsPanel, "📻 Pad-uri Emisie (24)"),
                ["Playlist"] = (SlotPlaylist, PlaylistPanel, "📂 Playlist")
            };

            // Detach all slots from hidden staging grid so they can live in LeftStack / RightStack
            foreach (var k in AllModuleKeys) ModuleStaging.Children.Remove(_detachMap[k].slot);

            LoadSettings();
            BuildEqUi();
            BuildPadsUi();
            LstPlaylist.ItemsSource = _visibleTracks;
            LstP3Jingles.ItemsSource = _visibleJingles;
            LstMainBg.ItemsSource = _mainBgItems;
            LstP3Bg.ItemsSource = _p3BgItems;

            RebuildColumns();
            RefreshAudioDevices();
            RestoreStateToUi();

            _p1.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => OnDeckEnded(1)));
            _p2.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => OnDeckEnded(2)));
            _p3.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => { TxtP3Title.Text = "Pregătit"; UpdateCrossfaderAndDucking(); UpdateJingleRowStates(); UpdateNowPlaying(); }));
            _p1.PlaybackStarted += () => Dispatcher.BeginInvoke(new Action(UpdateNowPlaying));
            _p2.PlaybackStarted += () => Dispatcher.BeginInvoke(new Action(UpdateNowPlaying));
            _p3.PlaybackStarted += () => Dispatcher.BeginInvoke(new Action(() => { UpdateCrossfaderAndDucking(); UpdateJingleRowStates(); UpdateNowPlaying(); }));
            _cuePlayer.TrackEnded += () => Dispatcher.BeginInvoke(new Action(StopCue));
            _p1.LoadFailed += (name) => Dispatcher.BeginInvoke(new Action(() => { SetStatus($"⚠️ Eroare redare P1: {name}"); OnDeckEnded(1); }));
            _p2.LoadFailed += (name) => Dispatcher.BeginInvoke(new Action(() => { SetStatus($"⚠️ Eroare redare P2: {name}"); OnDeckEnded(2); }));
            _p3.LoadFailed += (name) => Dispatcher.BeginInvoke(new Action(() => { SetStatus($"⚠️ Eroare jingle P3: {name}"); TxtP3Title.Text = "Pregătit"; UpdateCrossfaderAndDucking(); }));

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _uiTimer.Tick += UiTimer_Tick;
            _uiTimer.Start();

            this.StateChanged += (s, ev) =>
            {
                if (this.WindowState == WindowState.Minimized) { PlaylistBgImage?.Pause(); P3BgImage?.Pause(); }
                else { PlaylistBgImage?.Resume(); P3BgImage?.Resume(); }
            };
            InitializeEmbeddedMixer();
            _isInitializing = false;
            UpdateCrossfaderAndDucking();
            SaveSettings();
        }

        private static string FmtMmSs(TimeSpan ts)
        {
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
        }

        private static string FmtSec(double? sec) => sec.HasValue ? FmtMmSs(TimeSpan.FromSeconds(sec.Value)) : "--:--";

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            if (root is ScrollViewer sv) return sv;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private void CenterItemInListBox(ListBox lb, object item)
        {
            if (lb == null || item == null) return;
            int idx = lb.Items.IndexOf(item);
            if (idx < 0) return;
            var sv = FindScrollViewer(lb);
            if (sv == null) { lb.ScrollIntoView(item); return; }
            if (sv.CanContentScroll)
            {
                double target = idx - (sv.ViewportHeight / 2.0) + 0.5;
                sv.ScrollToVerticalOffset(Math.Clamp(target, 0, Math.Max(0, sv.ScrollableHeight)));
            }
            else
            {
                lb.ScrollIntoView(item);
            }
        }

        // ---------------- ABOUT MODAL ----------------
        private void BtnAbout_Click(object sender, RoutedEventArgs e) => AboutOverlay.Visibility = Visibility.Visible;
        private void BtnCloseAbout_Click(object sender, RoutedEventArgs e) => AboutOverlay.Visibility = Visibility.Collapsed;
        private void BtnCopyPhone_Click(object sender, RoutedEventArgs e) { try { Clipboard.SetText("+40 766 517 650"); SetStatus("📋 Număr copiat: +40 766 517 650"); } catch { } }
        private void BtnOpenWhatsApp_Click(object sender, RoutedEventArgs e) { try { Process.Start(new ProcessStartInfo("https://wa.me/40766517650") { UseShellExecute = true }); } catch { } }

        // ---------------- WINDOW CONTROLS ----------------
        private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) { if (e.ClickCount == 2) ToggleMaximize(); else if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
        private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void BtnFullscreen_Click(object sender, RoutedEventArgs e) { _isFullscreen = !_isFullscreen; WindowState = _isFullscreen ? WindowState.Maximized : WindowState.Normal; }
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            _isInitializing = false;
            _saveDebounceTimer?.Stop();
            SaveSettingsNow(false);
            _uiTimer?.Stop();
            _autoMixTimer?.Stop();
            _p1FadeTimer?.Stop();
            _p2FadeTimer?.Stop();
            if (MixerHost != null) MixerHost.Child = null;
            _mixerWindow?.CloseFromHost();
            _mixerWindow = null;
            foreach (var key in _floatingWindows.Keys.ToList()) DockPanelBack(key, false);
            PlaylistBgImage?.Dispose();
            P3BgImage?.Dispose();
            _p1.Dispose(); _p2.Dispose(); _p3.Dispose(); _cuePlayer.Dispose();
            StopAllPads();

            AudioMixerBusManager.DisposeAll();
        }

        // ---------------- REORDER & SWAP COLUMNS ----------------
        private void EnsureValidColumnOrders()
        {
            string MapKey(string k) => k == "Mic" ? "Mixer" : k;
            var left = (_settings.LeftColumnOrder ?? new List<string>()).Select(MapKey).Where(k => AllModuleKeys.Contains(k)).Distinct().ToList();
            var right = (_settings.RightColumnOrder ?? new List<string>()).Select(MapKey).Where(k => AllModuleKeys.Contains(k) && !left.Contains(k)).Distinct().ToList();
            foreach (var k in AllModuleKeys)
            {
                if (!left.Contains(k) && !right.Contains(k))
                {
                    if (k == "Mixer" || k == "Pads" || k == "Playlist") right.Add(k);
                    else left.Add(k);
                }
            }
            _settings.LeftColumnOrder = left;
            _settings.RightColumnOrder = right;
        }

        private void RebuildColumns()
        {
            EnsureValidColumnOrders();
            LeftStack.Children.Clear();
            RightStack.Children.Clear();
            foreach (var k in _settings.LeftColumnOrder) LeftStack.Children.Add(_detachMap[k].slot);
            foreach (var k in _settings.RightColumnOrder) RightStack.Children.Add(_detachMap[k].slot);
        }

        private void BtnMoveUp_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key) return;
            EnsureValidColumnOrders();
            var list = _settings.LeftColumnOrder.Contains(key) ? _settings.LeftColumnOrder : _settings.RightColumnOrder;
            int idx = list.IndexOf(key);
            if (idx > 0) { list.RemoveAt(idx); list.Insert(idx - 1, key); RebuildColumns(); SaveSettings(); }
        }

        private void BtnMoveDown_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key) return;
            EnsureValidColumnOrders();
            var list = _settings.LeftColumnOrder.Contains(key) ? _settings.LeftColumnOrder : _settings.RightColumnOrder;
            int idx = list.IndexOf(key);
            if (idx >= 0 && idx < list.Count - 1) { list.RemoveAt(idx); list.Insert(idx + 1, key); RebuildColumns(); SaveSettings(); }
        }

        private void BtnSwapCol_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key) return;
            EnsureValidColumnOrders();
            if (_settings.LeftColumnOrder.Remove(key)) _settings.RightColumnOrder.Insert(0, key);
            else if (_settings.RightColumnOrder.Remove(key)) _settings.LeftColumnOrder.Add(key);
            RebuildColumns(); SaveSettings();
            SetStatus($"⇄ Modulul {key} a fost mutat pe partea opusă.");
        }

        // ---------------- RESIZE THUMBS ----------------
        private void ThumbMixer_DragDelta(object sender, DragDeltaEventArgs e)
        {
            double next = Math.Clamp(MixerHost.Height + e.VerticalChange, 160, 850);
            MixerHost.Height = next;
            _settings.MicListHeight = next;
        }
        private void ThumbPlaylist_DragDelta(object sender, DragDeltaEventArgs e)
        {
            double cur = double.IsNaN(PlaylistBoxWrap.Height) ? PlaylistBoxWrap.ActualHeight : PlaylistBoxWrap.Height;
            double next = Math.Clamp(cur + e.VerticalChange, 140, 950);
            PlaylistBoxWrap.Height = next;
            _settings.PlaylistHeight = next;
        }
        private void ThumbJingleList_DragDelta(object sender, DragDeltaEventArgs e)
        {
            double cur = double.IsNaN(P3ListBoxWrap.Height) ? P3ListBoxWrap.ActualHeight : P3ListBoxWrap.Height;
            double next = Math.Clamp(cur + e.VerticalChange, 70, 600);
            P3ListBoxWrap.Height = next;
            _settings.JingleListHeight = next;
        }

        // ---------------- DETACHABLE / FLOATING MODULES ----------------
        private void BtnDetach_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key || !_detachMap.ContainsKey(key)) return;
            if (_floatingWindows.ContainsKey(key)) DockPanelBack(key, true);
            else DetachPanel(key);
        }

        private void DetachPanel(string key)
        {
            if (_floatingWindows.ContainsKey(key)) return;
            var (slot, panel, title) = _detachMap[key];
            double curW = (panel as FrameworkElement)?.ActualWidth ?? 440;
            double curH = (panel as FrameworkElement)?.ActualHeight ?? 280;

            slot.Content = null;
            slot.Visibility = Visibility.Collapsed;

            if (key == "Organ") { RowOrgan.Height = new GridLength(0); SplitterOrgan.Visibility = Visibility.Collapsed; }
            if (key == "Playlist") { PlaylistBoxWrap.Height = double.NaN; ThumbPlaylist.Visibility = Visibility.Collapsed; }

            var win = new Window
            {
                Title = title,
                Background = new SolidColorBrush(Color.FromRgb(7, 11, 20)),
                Foreground = Brushes.White,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.CanResize,
                MinWidth = 280,
                MinHeight = 120,
                Width = Math.Max(340, curW + 14),
                Height = Math.Max(160, curH + 40),
                Owner = null
            };
            try { win.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")); } catch { }
            WindowChrome.SetWindowChrome(win, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0) });

            if (_settings.FloatingBounds.TryGetValue(key, out var rect))
            {
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = rect.Left; win.Top = rect.Top;
                win.Width = Math.Max(280, rect.Width); win.Height = Math.Max(120, rect.Height);
            }
            else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var grid = new Grid { Margin = new Thickness(4) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bar = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6, 6, 0, 0),
                Padding = new Thickness(8, 3, 4, 3),
                Cursor = Cursors.SizeAll
            };
            bar.MouseLeftButtonDown += (s, ev) => { if (ev.LeftButton == MouseButtonState.Pressed) win.DragMove(); };

            var barGrid = new Grid();
            barGrid.Children.Add(new TextBlock { Text = title, Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)), FontWeight = FontWeights.Bold, FontSize = 10, VerticalAlignment = VerticalAlignment.Center });
            var btnDock = new Button { Content = "↙ Înapoi în consolă", Style = (Style)FindResource("PillBtn"), FontSize = 8, Padding = new Thickness(6, 1, 6, 1), HorizontalAlignment = HorizontalAlignment.Right };
            btnDock.Click += (s, ev) => DockPanelBack(key, true);
            barGrid.Children.Add(btnDock);
            bar.Child = barGrid;

            var host = new Border { Child = panel };
            Grid.SetRow(bar, 0); Grid.SetRow(host, 1);
            grid.Children.Add(bar); grid.Children.Add(host);
            win.Content = grid; win.Tag = host;

            win.Closing += (s, ev) => { if (_floatingWindows.ContainsKey(key)) RestoreDockedPanel(key, win, host); };
            _floatingWindows[key] = win;
            win.Show();
        }

        private void RestoreDockedPanel(string key, Window win, Border host)
        {
            _settings.FloatingBounds[key] = new WindowRect { Left = win.Left, Top = win.Top, Width = win.Width, Height = win.Height };
            if (host != null) host.Child = null;
            var (slot, panel, _) = _detachMap[key];
            slot.Content = panel;
            slot.Visibility = Visibility.Visible;
            if (key == "Organ") { RowOrgan.Height = new GridLength(Math.Clamp(_settings.OrganHeight, 75, 420)); SplitterOrgan.Visibility = Visibility.Visible; }
            if (key == "Playlist") { PlaylistBoxWrap.Height = Math.Clamp(_settings.PlaylistHeight, 140, 950); ThumbPlaylist.Visibility = Visibility.Visible; }
            _floatingWindows.Remove(key);
        }

        private void DockPanelBack(string key, bool closeWin)
        {
            if (!_floatingWindows.TryGetValue(key, out var win)) return;
            RestoreDockedPanel(key, win, win.Tag as Border);
            if (closeWin) { try { win.Close(); } catch { } }
        }

        private void BtnResetLayout_Click(object sender, RoutedEventArgs e)
        {
            foreach (var key in _floatingWindows.Keys.ToList()) DockPanelBack(key, true);
            if (_mixerDetached) DockMixerBackIntoStudio();
            _settings.LeftColumnOrder = new List<string> { "P1", "P2", "Eq", "P3" };
            _settings.RightColumnOrder = new List<string> { "Mixer", "Pads", "Playlist" };
            _settings.LeftColumnWidth = 460;
            _settings.OrganHeight = 115;
            _settings.MicListHeight = 270;
            _settings.PlaylistHeight = 320;
            _settings.JingleListHeight = 140;
            ColLeft.Width = new GridLength(460);
            RowOrgan.Height = new GridLength(115);
            MixerHost.Height = 270;
            PlaylistBoxWrap.Height = 320;
            P3ListBoxWrap.Height = 140;
            _settings.ShowLightOrgan = _settings.ShowMicPanel = _settings.ShowPadsPanel = _settings.ShowEqPanel = true;
            RebuildColumns();
            ApplyDrawerVisibility();
            SaveSettings();
            SetStatus("↺ Aranjamentul a fost resetat.");
        }

        // ---------------- DRAWER TOGGLES ----------------
        private void BtnToggleOrgan_Click(object sender, RoutedEventArgs e) { _settings.ShowLightOrgan = !_settings.ShowLightOrgan; ApplyDrawerVisibility(); SaveSettings(); }
        private void BtnToggleMixer_Click(object sender, RoutedEventArgs e)
        {
            if (_mixerDetached && _mixerWindow != null && !_mixerWindow.IsDisposed)
            {
                _settings.ShowMicPanel = true;
                if (!_mixerWindow.Visible || _mixerWindow.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                    _mixerWindow.RestoreFromHost();
                else
                    DockMixerBackIntoStudio();
                ApplyDrawerVisibility();
                SaveSettings();
                return;
            }
            _settings.ShowMicPanel = !_settings.ShowMicPanel;
            ApplyDrawerVisibility();
            SaveSettings();
        }
        private void BtnTogglePads_Click(object sender, RoutedEventArgs e) { _settings.ShowPadsPanel = !_settings.ShowPadsPanel; ApplyDrawerVisibility(); SaveSettings(); }
        private void BtnToggleEq_Click(object sender, RoutedEventArgs e) { _settings.ShowEqPanel = !_settings.ShowEqPanel; ApplyDrawerVisibility(); SaveSettings(); }

        private void ApplyDrawerVisibility()
        {
            bool showOrganDocked = _settings.ShowLightOrgan && !_floatingWindows.ContainsKey("Organ");
            SlotOrgan.Visibility = showOrganDocked ? Visibility.Visible : Visibility.Collapsed;
            SplitterOrgan.Visibility = SlotOrgan.Visibility;
            if (showOrganDocked) RowOrgan.Height = new GridLength(Math.Clamp(_settings.OrganHeight, 75, 420));
            else RowOrgan.Height = new GridLength(0);

            SlotMixer.Visibility = (_settings.ShowMicPanel && !_mixerDetached) ? Visibility.Visible : Visibility.Collapsed;
            SlotPads.Visibility = (_settings.ShowPadsPanel && !_floatingWindows.ContainsKey("Pads")) ? Visibility.Visible : Visibility.Collapsed;
            SlotEq.Visibility = (_settings.ShowEqPanel && !_floatingWindows.ContainsKey("Eq")) ? Visibility.Visible : Visibility.Collapsed;

            BtnTogOrgan.Content = _settings.ShowLightOrgan ? "🌈 Orgă: ON" : "🌈 Orgă: OFF";
            BtnTogMixer.Content = _mixerDetached ? "🎛️ Mixer: Fereastră" : (_settings.ShowMicPanel ? "🎛️ Mixer: ON" : "🎛️ Mixer: OFF");
            BtnTogPads.Content = _settings.ShowPadsPanel ? "📻 Pad-uri: ON" : "📻 Pad-uri: OFF";
            BtnTogEq.Content = _settings.ShowEqPanel ? "🎚️ EQ: ON" : "🎚️ EQ: OFF";
        }

        private void CmbOrganMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || CmbOrganMode.SelectedIndex < 0) return;
            _settings.LightOrganMode = CmbOrganMode.SelectedIndex;
            MainLightOrgan.Mode = _settings.LightOrganMode;
            SaveSettings();
        }

        private void CmbEqOrganMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || CmbEqOrganMode.SelectedIndex < 0) return;
            _settings.EqOrganMode = CmbEqOrganMode.SelectedIndex;
            SaveSettings();
        }

        // ---------------- SLEEP TIMER ----------------
        private void CmbSleep_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || CmbSleep.SelectedItem is not ComboBoxItem ci) return;
            if (int.TryParse(ci.Tag?.ToString(), out int mins) && mins > 0) { _sleepEndUtc = DateTime.UtcNow.AddMinutes(mins); TxtSleepBadge.Text = $"{mins}:00"; }
            else { _sleepEndUtc = null; TxtSleepBadge.Text = ""; }
        }

        // ---------------- AUDIO DEVICES ----------------
        private void BtnRefreshDevices_Click(object sender, RoutedEventArgs e) { RefreshAudioDevices(); SetStatus("🔄 Plăcile de sunet Windows au fost actualizate."); }


        private void RefreshAudioDevices()
        {
            bool prev = _isInitializing; _isInitializing = true;
            _outputDevices = NativeAudioDeviceManager.GetOutputDevices("Implicit Sistem");
            var deckOutputs = NativeAudioDeviceManager.GetOutputDevices("Implicit (Master)");

            BindCombo(CmbMasterDevice, _outputDevices, _settings.MasterDeviceId, _settings.MasterDeviceName);
            BindCombo(CmbP1Device, deckOutputs, _settings.P1DeviceId, _settings.P1DeviceName);
            BindCombo(CmbP2Device, deckOutputs, _settings.P2DeviceId, _settings.P2DeviceName);
            BindCombo(CmbP3Device, deckOutputs, _settings.P3DeviceId, _settings.P3DeviceName);
            BindCombo(CmbPadsDevice, deckOutputs, _settings.PadsDeviceId, _settings.PadsDeviceName);
            BindCombo(CmbPlaylistDevice, deckOutputs, _settings.PlaylistDeviceId, _settings.PlaylistDeviceName);

            RefreshChannelModes();
            _isInitializing = prev;
        }

        private void BindCombo(ComboBox cmb, List<AudioDeviceItem> items, string selectedId, string fallbackName = "")
        {
            cmb.ItemsSource = null; cmb.ItemsSource = items;
            AudioDeviceItem match = null;
            if (!string.IsNullOrEmpty(selectedId))
                match = items.FirstOrDefault(x => string.Equals(x.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (match == null && !string.IsNullOrEmpty(fallbackName))
            {
                string norm(string s) => (s ?? "").Replace("★ ", "").Replace("🔊 ", "").Trim();
                string fn = norm(fallbackName);
                match = items.FirstOrDefault(x => !string.IsNullOrEmpty(x.Id) && string.Equals(norm(x.Name), fn, StringComparison.OrdinalIgnoreCase));
            }
            cmb.SelectedItem = match ?? items.FirstOrDefault();
        }

        private void RefreshChannelModes()
        {
            var modes = NativeAudioDeviceManager.GetSupportedChannelModes(_settings.MasterDeviceId);
            CmbChannels.ItemsSource = modes;
            var match = modes.FirstOrDefault(m => m.Channels == _settings.ChannelMode) ?? modes.FirstOrDefault(m => m.IsActiveInWindows) ?? modes.FirstOrDefault();
            CmbChannels.SelectedItem = match;
            if (match != null) _settings.ChannelMode = match.Channels;
        }

        private void CmbMasterDevice_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.MasterDeviceId = (CmbMasterDevice.SelectedItem as AudioDeviceItem)?.Id ?? ""; _settings.MasterDeviceName = (CmbMasterDevice.SelectedItem as AudioDeviceItem)?.Name ?? "";
            RefreshChannelModes();
            _p1.RefreshMasterRouting(_settings.MasterDeviceId);
            _p2.RefreshMasterRouting(_settings.MasterDeviceId);
            _p3.RefreshMasterRouting(_settings.MasterDeviceId);
            _cuePlayer.RefreshMasterRouting(_settings.MasterDeviceId);
            AudioMixerBusManager.SetMasterAgc(_settings.AgcMasterEnabled, _settings.MasterDeviceId);
            SaveSettings(); RefreshAllSourceColors();
        }
        private void CmbChannels_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbChannels.SelectedItem is ChannelModeItem item) { _settings.ChannelMode = item.Channels; SaveSettings(); } }
        private string GetEffectiveDeckDevice(string deckDevId) => !string.IsNullOrEmpty(deckDevId) ? deckDevId : _settings.PlaylistDeviceId;

        private void CmbP1Device_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.P1DeviceId = (CmbP1Device.SelectedItem as AudioDeviceItem)?.Id ?? ""; _settings.P1DeviceName = (CmbP1Device.SelectedItem as AudioDeviceItem)?.Name ?? ""; _p1.SetDevice(GetEffectiveDeckDevice(_settings.P1DeviceId), _settings.MasterDeviceId); SaveSettings(); RefreshAllSourceColors(); }
        private void CmbP2Device_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.P2DeviceId = (CmbP2Device.SelectedItem as AudioDeviceItem)?.Id ?? ""; _settings.P2DeviceName = (CmbP2Device.SelectedItem as AudioDeviceItem)?.Name ?? ""; _p2.SetDevice(GetEffectiveDeckDevice(_settings.P2DeviceId), _settings.MasterDeviceId); SaveSettings(); RefreshAllSourceColors(); }
        private void CmbP3Device_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.P3DeviceId = (CmbP3Device.SelectedItem as AudioDeviceItem)?.Id ?? ""; _settings.P3DeviceName = (CmbP3Device.SelectedItem as AudioDeviceItem)?.Name ?? ""; _p3.SetDevice(_settings.P3DeviceId, _settings.MasterDeviceId); SaveSettings(); RefreshAllSourceColors(); }
        private void CmbPadsDevice_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.PadsDeviceId = (CmbPadsDevice.SelectedItem as AudioDeviceItem)?.Id ?? ""; _settings.PadsDeviceName = (CmbPadsDevice.SelectedItem as AudioDeviceItem)?.Name ?? ""; SaveSettings(); RefreshAllSourceColors(); }
        private void CmbPlaylistDevice_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.PlaylistDeviceId = (CmbPlaylistDevice.SelectedItem as AudioDeviceItem)?.Id ?? ""; _settings.PlaylistDeviceName = (CmbPlaylistDevice.SelectedItem as AudioDeviceItem)?.Name ?? ""; _cuePlayer.SetDevice(_settings.PlaylistDeviceId, _settings.MasterDeviceId); SaveSettings(); RefreshAllSourceColors(); }

        // ---------------- 5 VOLUMES ----------------
        private void SldP1Vol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtP1Vol == null) return; _settings.P1Volume = (float)(e.NewValue / 100.0); TxtP1Vol.Text = $"{Math.Round(e.NewValue)}%"; _p1.SetVolume(_settings.P1Volume); }
        private void SldP2Vol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtP2Vol == null) return; _settings.P2Volume = (float)(e.NewValue / 100.0); TxtP2Vol.Text = $"{Math.Round(e.NewValue)}%"; _p2.SetVolume(_settings.P2Volume); }
        private void SldP3Vol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtP3Vol == null) return; _settings.P3Volume = (float)(e.NewValue / 100.0); TxtP3Vol.Text = $"{Math.Round(e.NewValue)}%"; _p3.SetVolume(_settings.P3Volume); }
        private void SldPadsVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtPadsVol == null) return; _settings.PadsVolume = (float)(e.NewValue / 100.0); TxtPadsVol.Text = $"{Math.Round(e.NewValue)}%"; foreach (var p in _activePads) p.SetVolume(_settings.PadsVolume); }
        private void SldPlaylistVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtPlaylistVol == null) return; _settings.PlaylistVolume = (float)(e.NewValue / 100.0); TxtPlaylistVol.Text = $"{Math.Round(e.NewValue)}%"; _cuePlayer.SetVolume(_settings.PlaylistVolume); }

        // ---------------- PITCH & BPM ----------------
        private void ApplyDeckPitch(int deck, double pct)
        {
            pct = Math.Clamp(pct, -16.0, 16.0);
            if (deck == 1) { _p1PitchPct = pct; _p1.SetPlaybackRate(1.0 + pct / 100.0); if (SldP1Pitch != null && Math.Abs(SldP1Pitch.Value - pct) > 0.01) SldP1Pitch.Value = pct; if (TxtP1Pitch != null) TxtP1Pitch.Text = $"{(pct > 0 ? "+" : "")}{pct:0.0}%"; }
            else { _p2PitchPct = pct; _p2.SetPlaybackRate(1.0 + pct / 100.0); if (SldP2Pitch != null && Math.Abs(SldP2Pitch.Value - pct) > 0.01) SldP2Pitch.Value = pct; if (TxtP2Pitch != null) TxtP2Pitch.Text = $"{(pct > 0 ? "+" : "")}{pct:0.0}%"; }
            UpdateDeckBpmLabel(deck);
        }
        private void UpdateDeckBpmLabel(int deck)
        {
            var baseBpm = deck == 1 ? _p1BaseBpm : _p2BaseBpm;
            var pct = deck == 1 ? _p1PitchPct : _p2PitchPct;
            var lbl = deck == 1 ? TxtP1Bpm : TxtP2Bpm;
            if (lbl != null) lbl.Text = baseBpm.HasValue ? $"{baseBpm.Value * (1.0 + pct / 100.0):0.0} BPM" : "-- BPM";
        }
        private void SldP1Pitch_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_isInitializing) ApplyDeckPitch(1, e.NewValue); }
        private void SldP2Pitch_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_isInitializing) ApplyDeckPitch(2, e.NewValue); }
        private void BtnPitchReset_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is string s && int.TryParse(s, out int d)) ApplyDeckPitch(d, 0); }

        private void ToggleMixBpm()
        {
            _settings.BpmAutoMixEnabled = !_settings.BpmAutoMixEnabled;
            UpdateCrossfaderAndDucking();
            SaveSettings();
        }
        private void BtnSyncBpm_Click(object sender, RoutedEventArgs e)
        {
            int master = _p1.IsPlaying ? 1 : (_p2.IsPlaying ? 2 : _settings.TargetDeck);
            int slave = master == 1 ? 2 : 1;
            var bm = master == 1 ? _p1BaseBpm : _p2BaseBpm;
            var bs = slave == 1 ? _p1BaseBpm : _p2BaseBpm;
            if (!bm.HasValue || !bs.HasValue || bs.Value <= 0) { SetStatus("⚡ Ambele deck-uri au nevoie de BPM detectat."); return; }
            double targetBpm = bm.Value * (1.0 + (master == 1 ? _p1PitchPct : _p2PitchPct) / 100.0);
            ApplyDeckPitch(slave, Math.Clamp(((targetBpm / bs.Value) - 1.0) * 100.0, -16.0, 16.0));
        }

        // ---------------- HOT CUES & LOOP ----------------
        private void RefreshHotCuesUi(int deck)
        {
            string path = (deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) ?? "";
            _settings.TrackHotCues.TryGetValue(path.ToLowerInvariant(), out var cues);
            var btns = deck == 1 ? new[] { BtnP1Cue0, BtnP1Cue1, BtnP1Cue2, BtnP1Cue3 } : new[] { BtnP2Cue0, BtnP2Cue1, BtnP2Cue2, BtnP2Cue3 };
            var accent = (Brush)FindResource(deck == 1 ? "AccentCyan" : "AccentOrange");
            var defBd = (Brush)FindResource("BorderStrong");
            for (int i = 0; i < 4; i++)
            {
                double? val = (cues != null && cues.Length > i) ? cues[i] : null;
                btns[i].Content = $"C{i + 1} {FmtSec(val)}";
                btns[i].BorderBrush = val.HasValue ? accent : defBd;
                btns[i].Foreground = val.HasValue ? accent : (Brush)FindResource("TextMuted");
            }
            var wf = deck == 1 ? WfP1 : WfP2;
            var tot = (deck == 1 ? _p1 : _p2).TotalTime.TotalSeconds;
            wf?.SetHotCues(cues, tot);
        }
        private void BtnHotCue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string tag) return;
            var parts = tag.Split(':'); int deck = int.Parse(parts[0]), idx = int.Parse(parts[1]);
            var player = deck == 1 ? _p1 : _p2;
            if (string.IsNullOrEmpty(player.CurrentFile)) return;
            string key = player.CurrentFile.ToLowerInvariant();
            if (!_settings.TrackHotCues.TryGetValue(key, out var cues) || cues == null || cues.Length != 4) { cues = new double?[4]; _settings.TrackHotCues[key] = cues; }
            if (cues[idx].HasValue) { player.SeekSeconds(cues[idx].Value); if (!player.IsPlaying) player.Play(); }
            else { cues[idx] = Math.Round(player.CurrentTime.TotalSeconds, 2); RefreshHotCuesUi(deck); SaveSettings(); }
        }
        private void BtnHotCue_RightClick(object sender, MouseButtonEventArgs e)
        {
            if ((sender as Button)?.Tag is not string tag) return;
            var parts = tag.Split(':'); int deck = int.Parse(parts[0]), idx = int.Parse(parts[1]);
            string path = (deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) ?? "";
            if (_settings.TrackHotCues.TryGetValue(path.ToLowerInvariant(), out var cues) && cues != null && cues.Length > idx) { cues[idx] = null; RefreshHotCuesUi(deck); SaveSettings(); }
        }
        private void BtnClearCues_Click(object sender, RoutedEventArgs e)
        {
            int deck = int.Parse((sender as Button).Tag.ToString());
            _settings.TrackHotCues.Remove(((deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) ?? "").ToLowerInvariant());
            RefreshHotCuesUi(deck); SaveSettings();
        }

        private void RefreshLoopUi(int deck)
        {
            bool act = deck == 1 ? _p1LoopActive : _p2LoopActive;
            (deck == 1 ? BtnP1LoopIn : BtnP2LoopIn).BorderBrush = (deck == 1 ? _p1LoopIn : _p2LoopIn).HasValue ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("BorderStrong");
            (deck == 1 ? BtnP1LoopOut : BtnP2LoopOut).BorderBrush = (deck == 1 ? _p1LoopOut : _p2LoopOut).HasValue ? (Brush)FindResource("AccentAmber") : (Brush)FindResource("BorderStrong");
            (deck == 1 ? BtnP1LoopExit : BtnP2LoopExit).BorderBrush = act ? (Brush)FindResource("AccentRose") : (Brush)FindResource("BorderStrong");
        }
        private void BtnLoopBeat_Click(object sender, RoutedEventArgs e)
        {
            var parts = (sender as Button).Tag.ToString().Split(':');
            int deck = int.Parse(parts[0]); double beats = double.Parse(parts[1], CultureInfo.InvariantCulture);
            var player = deck == 1 ? _p1 : _p2;
            if (string.IsNullOrEmpty(player.CurrentFile)) return;
            double bpm = ((deck == 1 ? _p1BaseBpm : _p2BaseBpm) ?? 120.0) * player.PlaybackRate;
            double start = player.CurrentTime.TotalSeconds;
            double end = Math.Min(player.TotalTime.TotalSeconds - 0.05, start + (60.0 / Math.Max(40, bpm)) * beats);
            if (deck == 1) { _p1LoopIn = start; _p1LoopOut = end; _p1LoopActive = true; } else { _p2LoopIn = start; _p2LoopOut = end; _p2LoopActive = true; }
            RefreshLoopUi(deck);
        }
        private void BtnLoopIn_Click(object sender, RoutedEventArgs e) { int d = int.Parse((sender as Button).Tag.ToString()); double c = (d == 1 ? _p1 : _p2).CurrentTime.TotalSeconds; if (d == 1) _p1LoopIn = c; else _p2LoopIn = c; RefreshLoopUi(d); }
        private void BtnLoopOut_Click(object sender, RoutedEventArgs e)
        {
            int d = int.Parse((sender as Button).Tag.ToString()); double c = (d == 1 ? _p1 : _p2).CurrentTime.TotalSeconds;
            if (d == 1) { if (!_p1LoopIn.HasValue) _p1LoopIn = Math.Max(0, c - 2); if (c > _p1LoopIn + 0.05) { _p1LoopOut = c; _p1LoopActive = true; } }
            else { if (!_p2LoopIn.HasValue) _p2LoopIn = Math.Max(0, c - 2); if (c > _p2LoopIn + 0.05) { _p2LoopOut = c; _p2LoopActive = true; } }
            RefreshLoopUi(d);
        }
        private void BtnLoopExit_Click(object sender, RoutedEventArgs e) { int d = int.Parse((sender as Button).Tag.ToString()); if (d == 1) { _p1LoopActive = false; _p1LoopIn = _p1LoopOut = null; } else { _p2LoopActive = false; _p2LoopIn = _p2LoopOut = null; } RefreshLoopUi(d); }

        // ---------------- EMBEDDED MIXER, CROSSFADER, AUTO-MIX & FADES ----------------
        private void InitializeEmbeddedMixer()
        {
            if (_mixerWindow != null && !_mixerWindow.IsDisposed) return;
            _mixerWindow = new DJGopMixer.Forms.MainForm(false, embeddedInStudio: true);

            _mixerWindow.ExternalCrossfaderChanged += pos01 =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_autoMixActive)
                    {
                        _autoMixTimer?.Stop();
                        _autoMixActive = false;
                        _xfInfoText = "Manual";
                    }
                    _syncingFromMixer = true;
                    try
                    {
                        _crossfaderPos = Math.Clamp(pos01 * 100.0, 0.0, 100.0);
                        UpdateCrossfaderAndDucking();
                    }
                    finally { _syncingFromMixer = false; }
                }));
            };

            _mixerWindow.RequestDockBack += () => Dispatcher.BeginInvoke(new Action(DockMixerBackIntoStudio));
            _mixerWindow.ColorsChanged += () => Dispatcher.BeginInvoke(new Action(RefreshAllSourceColors));

            _mixerWindow.StudioCrossfaderEnabledChanged += en => Dispatcher.BeginInvoke(new Action(() =>
            {
                _settings.CrossfaderEnabled = en;
                UpdateCrossfaderAndDucking();
                SaveSettings();
            }));

            _mixerWindow.StudioMixModeChanged += mode => Dispatcher.BeginInvoke(new Action(() =>
            {
                _settings.MixMode = (mode == "p1" || mode == "p2") ? mode : "both";
                if (_settings.MixMode == "p1") _settings.TargetDeck = 1;
                else if (_settings.MixMode == "p2") _settings.TargetDeck = 2;
                if (_settings.MixMode != "both" && _autoMixActive)
                {
                    _autoMixTimer?.Stop();
                    _autoMixActive = false;
                }
                _xfInfoText = _settings.MixMode == "p1" ? "Doar P1 (100%)" : (_settings.MixMode == "p2" ? "Doar P2 (100%)" : (_settings.AutoMixSeconds > 0 ? $"Auto-Mix ({_settings.AutoMixSeconds}s)" : "Manual"));
                UpdateDeckFlagUi();
                UpdateCrossfaderAndDucking();
                SaveSettings();
            }));

            _mixerWindow.StudioCrossfaderCenterRequested += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                _crossfaderPos = 50.0;
                UpdateCrossfaderAndDucking();
            }));

            _mixerWindow.StudioAutoMixSecondsChanged += sec => Dispatcher.BeginInvoke(new Action(() =>
            {
                _settings.AutoMixSeconds = sec;
                _xfInfoText = sec > 0 ? $"Auto-Mix ({sec}s)" : "Manual";
                _mixerWindow?.SetAutoFadeDurationFromHost(sec);
                UpdateCrossfaderAndDucking();
                SaveSettings();
            }));

            _mixerWindow.StudioCrossfaderCurveChanged += curve => Dispatcher.BeginInvoke(new Action(() =>
            {
                _settings.CrossfaderCurve = curve;
                UpdateCrossfaderAndDucking();
                SaveSettings();
            }));

            _mixerWindow.StudioMixBpmToggled += () => Dispatcher.BeginInvoke(new Action(ToggleMixBpm));
            _mixerWindow.StudioSyncBpmRequested += () => Dispatcher.BeginInvoke(new Action(() => BtnSyncBpm_Click(this, new RoutedEventArgs())));

            _mixerWindow.StudioFadeInChanged += v => Dispatcher.BeginInvoke(new Action(() =>
            {
                _settings.FadeInSec = v;
                UpdateCrossfaderAndDucking();
                SaveSettings();
            }));

            _mixerWindow.StudioFadeOutChanged += v => Dispatcher.BeginInvoke(new Action(() =>
            {
                _settings.FadeOutSec = v;
                UpdateCrossfaderAndDucking();
                SaveSettings();
            }));

            _mixerWindow.StudioCancelMixRequested += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                _autoMixTimer?.Stop();
                _autoMixActive = false;
                _xfInfoText = "Anulat";
                UpdateCrossfaderAndDucking();
            }));

            DockMixerBackIntoStudio();
            RefreshAllSourceColors();
            ApplyEqToDecks();
        }

        private string ResolveDeviceIdForSource(string source)
        {
            string id = source switch
            {
                "Master" => _settings.MasterDeviceId,
                "P1" => !string.IsNullOrEmpty(_settings.P1DeviceId) ? _settings.P1DeviceId : (!string.IsNullOrEmpty(_settings.PlaylistDeviceId) ? _settings.PlaylistDeviceId : _settings.MasterDeviceId),
                "P2" => !string.IsNullOrEmpty(_settings.P2DeviceId) ? _settings.P2DeviceId : (!string.IsNullOrEmpty(_settings.PlaylistDeviceId) ? _settings.PlaylistDeviceId : _settings.MasterDeviceId),
                "P3" => !string.IsNullOrEmpty(_settings.P3DeviceId) ? _settings.P3DeviceId : _settings.MasterDeviceId,
                "Pads" => !string.IsNullOrEmpty(_settings.PadsDeviceId) ? _settings.PadsDeviceId : _settings.MasterDeviceId,
                "Playlist" => !string.IsNullOrEmpty(_settings.PlaylistDeviceId) ? _settings.PlaylistDeviceId : _settings.MasterDeviceId,
                _ => _settings.MasterDeviceId
            };
            if (string.IsNullOrEmpty(id))
            {
                try { using var def = NativeAudioDeviceManager.ResolveOutputDevice("", ""); id = def?.ID ?? ""; } catch { }
            }
            return id ?? "";
        }

        private static Color ToWpfColor(System.Drawing.Color c) => Color.FromRgb(c.R, c.G, c.B);
        private static System.Drawing.Color ToWinColor(Color c) => System.Drawing.Color.FromArgb(c.R, c.G, c.B);

        private void BtnSourceColor_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string source || _mixerWindow == null || _mixerWindow.IsDisposed) return;
            string devId = ResolveDeviceIdForSource(source);
            int? curIdx = _mixerWindow.GetOutputColorIndex(devId);

            var menu = new ContextMenu
            {
                Background = new SolidColorBrush(Color.FromRgb(17, 22, 39)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1)
            };

            var defItem = new MenuItem { Header = "Implicit (Tema globală Mixer)", IsChecked = !curIdx.HasValue, Foreground = Brushes.White };
            defItem.Click += (s, ev) => _mixerWindow.SetOutputColorFromHost(devId, null);
            menu.Items.Add(defItem);
            menu.Items.Add(new Separator());

            for (int i = 0; i < DJGopMixer.Models.MixerThemes.All.Length; i++)
            {
                int idx = i;
                var t = DJGopMixer.Models.MixerThemes.All[i];
                var wc = ToWpfColor(t.Primary);
                var swatch = new Border { Width = 12, Height = 12, Background = new SolidColorBrush(wc), BorderBrush = Brushes.White, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) };
                var item = new MenuItem { Header = t.Name, Icon = swatch, IsChecked = curIdx == idx, Foreground = Brushes.White };
                item.Click += (s, ev) => _mixerWindow.SetOutputColorFromHost(devId, idx);
                menu.Items.Add(item);
            }
            menu.PlacementTarget = sender as UIElement;
            menu.IsOpen = true;
        }

        private void RefreshAllSourceColors()
        {
            if (_mixerWindow == null || _mixerWindow.IsDisposed) return;

            Color cMaster = ToWpfColor(_mixerWindow.GetEffectiveOutputColor(ResolveDeviceIdForSource("Master")));
            Color cP1 = ToWpfColor(_mixerWindow.GetEffectiveOutputColor(ResolveDeviceIdForSource("P1")));
            Color cP2 = ToWpfColor(_mixerWindow.GetEffectiveOutputColor(ResolveDeviceIdForSource("P2")));
            Color cP3 = ToWpfColor(_mixerWindow.GetEffectiveOutputColor(ResolveDeviceIdForSource("P3")));
            Color cPads = ToWpfColor(_mixerWindow.GetEffectiveOutputColor(ResolveDeviceIdForSource("Pads")));
            Color cPl = ToWpfColor(_mixerWindow.GetEffectiveOutputColor(ResolveDeviceIdForSource("Playlist")));

            Brush bMaster = FreezeBrush(cMaster.R, cMaster.G, cMaster.B);
            Brush bP1 = FreezeBrush(cP1.R, cP1.G, cP1.B);
            Brush bP2 = FreezeBrush(cP2.R, cP2.G, cP2.B);
            Brush bP3 = FreezeBrush(cP3.R, cP3.G, cP3.B);
            Brush bPads = FreezeBrush(cPads.R, cPads.G, cPads.B);
            Brush bPl = FreezeBrush(cPl.R, cPl.G, cPl.B);

            _p1Accent = cP1; _p2Accent = cP2; _p3Accent = cP3;
            _p1PulseBrush = bP1; _p2PulseBrush = bP2; _p3PulseBrush = bP3;
            _p3IdleBorderBrush = bP3;

            if (BtnMasterColor != null) BtnMasterColor.Background = bMaster;
            if (MixerPanel != null) MixerPanel.BorderBrush = bMaster;

            if (BtnP1Color != null) BtnP1Color.Background = bP1;
            if (BadgeP1 != null) { BadgeP1.BorderBrush = bP1; BadgeP1.Background = FreezeBrush((byte)(cP1.R / 4), (byte)(cP1.G / 4), (byte)(cP1.B / 4)); }
            if (BtnP1Play != null) { BtnP1Play.Foreground = bP1; BtnP1Play.BorderBrush = bP1; }
            if (VuP1 != null) VuP1.Foreground = bP1;
            WfP1?.SetAccent(cP1);
            if (TxtP1Cur != null) TxtP1Cur.Foreground = bP1;
            if (TxtP1Bpm != null) TxtP1Bpm.Foreground = bP1;
            if (TxtP1Vol != null) TxtP1Vol.Foreground = bP1;
            if (TxtP1Pitch != null) TxtP1Pitch.Foreground = bP1;

            if (BtnP2Color != null) BtnP2Color.Background = bP2;
            if (BadgeP2 != null) { BadgeP2.BorderBrush = bP2; BadgeP2.Background = FreezeBrush((byte)(cP2.R / 4), (byte)(cP2.G / 4), (byte)(cP2.B / 4)); }
            if (BtnP2Play != null) { BtnP2Play.Foreground = bP2; BtnP2Play.BorderBrush = bP2; }
            if (VuP2 != null) VuP2.Foreground = bP2;
            WfP2?.SetAccent(cP2);
            if (TxtP2Cur != null) TxtP2Cur.Foreground = bP2;
            if (TxtP2Bpm != null) TxtP2Bpm.Foreground = bP2;
            if (TxtP2Vol != null) TxtP2Vol.Foreground = bP2;
            if (TxtP2Pitch != null) TxtP2Pitch.Foreground = bP2;

            if (BtnP3Color != null) BtnP3Color.Background = bP3;
            if (BadgeP3 != null) { BadgeP3.BorderBrush = bP3; BadgeP3.Background = FreezeBrush((byte)(cP3.R / 4), (byte)(cP3.G / 4), (byte)(cP3.B / 4)); }
            if (P3Panel != null && !_p3.IsPlaying) P3Panel.BorderBrush = bP3;
            if (TxtP3Countdown != null) TxtP3Countdown.Foreground = bP3;
            if (TxtP3Vol != null) TxtP3Vol.Foreground = bP3;

            if (BtnPadsColor != null) BtnPadsColor.Background = bPads;
            if (PadsPanel != null) PadsPanel.BorderBrush = bPads;

            if (BtnPlaylistColor != null) BtnPlaylistColor.Background = bPl;
            if (PlaylistPanel != null) PlaylistPanel.BorderBrush = bPl;

            _mixerWindow.SetStudioDeckColors(ToWinColor(cP1), ToWinColor(cP2));
        }

        private void BtnDetachMixer_Click(object sender, RoutedEventArgs e)
        {
            if (_mixerDetached) DockMixerBackIntoStudio();
            else DetachMixerToFullWindow();
        }

        private void DetachMixerToFullWindow()
        {
            if (_mixerWindow == null || _mixerWindow.IsDisposed || _mixerDetached) return;
            _mixerDetached = true;
            MixerHost.Child = null;
            SlotMixer.Visibility = Visibility.Collapsed;
            _mixerWindow.AttachSurfaceFromHost();
            _mixerWindow.RestoreFromHost();
            ApplyDrawerVisibility();
            PushStudioMixStateToMixer();
        }

        private void DockMixerBackIntoStudio()
        {
            if (_mixerWindow == null || _mixerWindow.IsDisposed) return;
            _mixerDetached = false;
            var surface = _mixerWindow.DetachSurfaceForHost();
            MixerHost.Child = surface;
            ApplyDrawerVisibility();
            PushStudioMixStateToMixer();
        }

        private void PushStudioMixStateToMixer()
        {
            if (_mixerWindow == null || _mixerWindow.IsDisposed) return;
            var (xf1, xf2) = ComputeCrossfaderGains();
            _mixerWindow.UpdateStudioMixStateFromHost(
                _settings.CrossfaderEnabled,
                _settings.AutoMixSeconds,
                _settings.CrossfaderCurve ?? "equal_power",
                _settings.BpmAutoMixEnabled,
                _settings.FadeInSec,
                _settings.FadeOutSec,
                _autoMixActive,
                _xfInfoText,
                (int)Math.Round(xf1 * 100),
                (int)Math.Round(xf2 * 100),
                _settings.MixMode ?? "both"
            );
            if (!_syncingFromMixer)
                _mixerWindow.SetCrossfaderFromHost((float)(_crossfaderPos / 100.0));
        }

        private (float xf1, float xf2) ComputeCrossfaderGains()
        {
            if (!_settings.CrossfaderEnabled || _settings.MixMode == "p1" || _settings.MixMode == "p2") return (1f, 1f);
            double pos = _crossfaderPos / 100.0;
            if (_settings.CrossfaderCurve == "equal_power")
            {
                float a = pos <= 0.02 ? 1f : (pos >= 0.98 ? 0f : (float)Math.Cos(pos * 0.5 * Math.PI));
                float b = pos <= 0.02 ? 0f : (pos >= 0.98 ? 1f : (float)Math.Sin(pos * 0.5 * Math.PI));
                return (a, b);
            }
            float la = pos <= 0.5 ? 1f : (float)Math.Max(0, 1.0 - (pos - 0.5) * 2.0);
            float lb = pos >= 0.5 ? 1f : (float)Math.Max(0, pos * 2.0);
            return (la, lb);
        }

        private void UpdateCrossfaderAndDucking()
        {
            float duckMult = 1.0f;
            if (_p3.IsPlaying && _settings.JingleDuckEnabled) duckMult = Math.Min(duckMult, 0.22f);

            var (xf1, xf2) = ComputeCrossfaderGains();
            _p1.SetExternalMultiplier(xf1 * duckMult);
            _p2.SetExternalMultiplier(xf2 * duckMult);
            _p3.SetExternalMultiplier(1.0f);
            PushStudioMixStateToMixer();
        }

        private void FadeOutDeck(int deck, double sec)
        {
            var player = deck == 1 ? _p1 : _p2;
            if (!player.IsPlaying) return;
            var timer = deck == 1 ? _p1FadeTimer : _p2FadeTimer; timer?.Stop();
            int steps = Math.Max(8, (int)(sec * 10)); int tick = 0; float start = player.GetFadeMultiplier();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) => { tick++; player.SetFadeMultiplier(start * Math.Max(0f, 1f - (float)tick / steps)); if (tick >= steps) { timer.Stop(); player.Stop(); UpdateNowPlaying(); } };
            if (deck == 1) _p1FadeTimer = timer; else _p2FadeTimer = timer; timer.Start();
        }
        private void ApplyFadeIn(int deck, double overrideSec = -1.0)
        {
            double dur = overrideSec > 0 ? overrideSec : _settings.FadeInSec;
            if (dur <= 0) return;
            var player = deck == 1 ? _p1 : _p2;
            var timer = deck == 1 ? _p1FadeTimer : _p2FadeTimer; timer?.Stop();
            player.SetFadeMultiplier(0.02f);
            int steps = Math.Max(8, (int)(dur * 10)); int tick = 0;
            bool eqPow = overrideSec > 0;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) =>
            {
                tick++;
                double t = Math.Min(1.0, (double)tick / steps);
                float mult = eqPow ? (float)Math.Sin(t * 0.5 * Math.PI) : (float)t;
                player.SetFadeMultiplier(t >= 1.0 ? 1.0f : mult);
                if (tick >= steps) timer.Stop();
            };
            if (deck == 1) _p1FadeTimer = timer; else _p2FadeTimer = timer; timer.Start();
        }

        private double GetManualSingleDeckCrossfadeSec(int deck)
        {
            if (_settings.AutoMixSeconds <= 0) return 0.0;
            bool isSingleTarget = (_settings.MixMode == "p1" && deck == 1) || (_settings.MixMode == "p2" && deck == 2);
            if (!isSingleTarget) return 0.0;
            var player = deck == 1 ? _p1 : _p2;
            return player.IsPlaying ? _settings.AutoMixSeconds : 0.0;
        }

        private void StartSingleDeckMix(int deck)
        {
            int fadeSec = _settings.AutoMixSeconds;
            if (fadeSec <= 0) return;
            var next = PickNextTrack(deck, true);
            if (next == null) return;
            _xfInfoText = $"Mix P{deck} ({fadeSec}s)";
            LoadTrackOnDeck(deck, next, true, crossfadeSec: fadeSec);
            PushStudioMixStateToMixer();
        }
        private void BtnP1Fade_Click(object sender, RoutedEventArgs e) => FadeOutDeck(1, _settings.FadeOutSec);
        private void BtnP2Fade_Click(object sender, RoutedEventArgs e) => FadeOutDeck(2, _settings.FadeOutSec);

        private void StartAutoMix(int fromDeck)
        {
            if (_autoMixActive || _settings.AutoMixSeconds <= 0) return;
            if (_settings.MixMode == "p1" || _settings.MixMode == "p2") return;
            int toDeck = fromDeck == 1 ? 2 : 1;
            var next = PickNextTrack(toDeck, true);
            if (next == null) return;

            _mixerWindow?.CancelAutoFadeFromHost();
            _autoMixActive = true;
            int fadeSec = _settings.AutoMixSeconds;
            _xfInfoText = $"Mix P{fromDeck}→P{toDeck} ({fadeSec}s)";

            LoadTrackOnDeck(toDeck, next, true);
            bool bpmMatched = false;
            double matchedPitch = 0;
            if (_settings.BpmAutoMixEnabled)
            {
                var bm = fromDeck == 1 ? _p1BaseBpm : _p2BaseBpm;
                var bs = toDeck == 1 ? _p1BaseBpm : _p2BaseBpm;
                if (bm.HasValue && bs.HasValue && bs.Value > 0)
                {
                    matchedPitch = Math.Clamp(((bm.Value / bs.Value) - 1.0) * 100.0, -16.0, 16.0);
                    ApplyDeckPitch(toDeck, matchedPitch);
                    bpmMatched = true;
                }
            }

            double startXf = _crossfaderPos, targetXf = toDeck == 1 ? 0 : 100;
            int steps = Math.Max(20, fadeSec * 10); int tick = 0;
            _autoMixTimer?.Stop();
            _autoMixTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _autoMixTimer.Tick += (s, e) =>
            {
                tick++;
                double t = Math.Min(1.0, (double)tick / steps);
                _crossfaderPos = startXf + (targetXf - startXf) * t;
                if (bpmMatched && t > 0.65)
                {
                    double rt = (t - 0.65) / 0.35;
                    ApplyDeckPitch(toDeck, matchedPitch * (1.0 - rt));
                }
                UpdateCrossfaderAndDucking();
                if (tick >= steps)
                {
                    _autoMixTimer.Stop();
                    _autoMixActive = false;
                    if (fromDeck == 1) _p1.Stop(); else _p2.Stop();
                    if (bpmMatched) ApplyDeckPitch(toDeck, 0);
                    _xfInfoText = $"Auto-Mix ({fadeSec}s)";
                    UpdateCrossfaderAndDucking();
                    UpdateRowStates();
                    UpdateNowPlaying();
                }
            };
            _autoMixTimer.Start();
            UpdateCrossfaderAndDucking();
        }

        // ---------------- DECK FLAGS ----------------
        private void BtnP1Rnd_Click(object sender, RoutedEventArgs e) { _settings.P1Random = !_settings.P1Random; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP1Rep_Click(object sender, RoutedEventArgs e) { _settings.P1RepeatList = !_settings.P1RepeatList; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP1Rep1_Click(object sender, RoutedEventArgs e) { _settings.P1RepeatOne = !_settings.P1RepeatOne; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP1StopAfter_Click(object sender, RoutedEventArgs e) { _p1StopAfter = !_p1StopAfter; UpdateDeckFlagUi(); }
        private void BtnTarget1_Click(object sender, RoutedEventArgs e) { _settings.TargetDeck = 1; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2Rnd_Click(object sender, RoutedEventArgs e) { _settings.P2Random = !_settings.P2Random; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2Rep_Click(object sender, RoutedEventArgs e) { _settings.P2RepeatList = !_settings.P2RepeatList; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2Rep1_Click(object sender, RoutedEventArgs e) { _settings.P2RepeatOne = !_settings.P2RepeatOne; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2StopAfter_Click(object sender, RoutedEventArgs e) { _p2StopAfter = !_p2StopAfter; UpdateDeckFlagUi(); }
        private void BtnTarget2_Click(object sender, RoutedEventArgs e) { _settings.TargetDeck = 2; UpdateDeckFlagUi(); SaveSettings(); }

        private void UpdateDeckFlagUi()
        {
            var cyan = (Brush)FindResource("AccentCyan"); var orange = (Brush)FindResource("AccentOrange");
            var emerald = (Brush)FindResource("AccentEmerald"); var amber = (Brush)FindResource("AccentAmber"); var muted = (Brush)FindResource("TextMuted");
            BtnP1Rnd.Foreground = _settings.P1Random ? cyan : muted; BtnP1Rep.Foreground = _settings.P1RepeatList ? emerald : muted;
            BtnP1Rep1.Foreground = _settings.P1RepeatOne ? amber : muted; BtnP1StopAfter.Foreground = _p1StopAfter ? orange : muted;
            BtnTarget1.BorderBrush = _settings.TargetDeck == 1 ? cyan : (Brush)FindResource("BorderStrong");
            BtnP2Rnd.Foreground = _settings.P2Random ? orange : muted; BtnP2Rep.Foreground = _settings.P2RepeatList ? emerald : muted;
            BtnP2Rep1.Foreground = _settings.P2RepeatOne ? amber : muted; BtnP2StopAfter.Foreground = _p2StopAfter ? orange : muted;
            BtnTarget2.BorderBrush = _settings.TargetDeck == 2 ? orange : (Brush)FindResource("BorderStrong");
        }

        // ---------------- DECK TRANSPORT ----------------
        private TrackItem PickNextTrack(int deck, bool isAuto)
        {
            if (isAuto && ((deck == 1 && _p1StopAfter) || (deck == 2 && _p2StopAfter))) { if (deck == 1) _p1StopAfter = false; else _p2StopAfter = false; UpdateDeckFlagUi(); return null; }
            while (_settings.PriorityQueuePaths.Count > 0)
            {
                string qPath = _settings.PriorityQueuePaths[0]; _settings.PriorityQueuePaths.RemoveAt(0);
                var found = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, qPath, StringComparison.OrdinalIgnoreCase));
                UpdateTabCounts(); if (_activeTab == "queue" || _activeTab == "all") RefreshPlaylistView(); SaveSettings();
                if (found != null) return found;
            }
            var pool = _activeTab == "fav" ? _allTracks.Where(t => t.IsFavorite).ToList() : _allTracks;
            if (pool.Count == 0) return null;
            bool rnd = deck == 1 ? _settings.P1Random : _settings.P2Random;
            bool rep = deck == 1 ? _settings.P1RepeatList : _settings.P2RepeatList;
            int idx = pool.FindIndex(t => t.FilePath == (deck == 1 ? _p1 : _p2).CurrentFile);
            if (rnd) { if (pool.Count == 1) return pool[0]; int r = _rng.Next(pool.Count); if (r == idx) r = (r + 1) % pool.Count; return pool[r]; }
            if (idx < 0) return pool[0];
            if (idx + 1 < pool.Count) return pool[idx + 1];
            return (rep || !isAuto) ? pool[0] : null;
        }

        private void OnDeckEnded(int deck)
        {
            var player = deck == 1 ? _p1 : _p2;
            if ((deck == 1 ? _settings.P1RepeatOne : _settings.P2RepeatOne) && !string.IsNullOrEmpty(player.CurrentFile)) { player.Seek(0); player.Play(); return; }
            if (!_autoMixActive) { var next = PickNextTrack(deck, true); if (next != null) LoadTrackOnDeck(deck, next, true); else { player.Stop(); UpdateRowStates(); UpdateNowPlaying(); } }
        }

        private void LoadTrackOnDeck(int deck, TrackItem item, bool autoPlay, double crossfadeSec = 0.0)
        {
            if (item == null || !File.Exists(item.FilePath)) return;
            var player = deck == 1 ? _p1 : _p2;
            ApplyDeckPitch(deck, 0);
            if (deck == 1) { _p1LoopActive = false; _p1LoopIn = _p1LoopOut = null; _p1SingleMixTriggeredFile = ""; }
            else { _p2LoopActive = false; _p2LoopIn = _p2LoopOut = null; _p2SingleMixTriggeredFile = ""; }

            string targetDev = GetEffectiveDeckDevice(deck == 1 ? _settings.P1DeviceId : _settings.P2DeviceId);
            string lowerKey = item.Title.ToLowerInvariant();
            if (_settings.TrackEqPresets.TryGetValue(lowerKey, out var savedEq) && savedEq != null && savedEq.Length == 10)
            {
                _updatingEqUi = true;
                for (int i = 0; i < 10; i++) _eqSliders[i].Value = savedEq[i];
                _updatingEqUi = false;
                TxtEqSong.Text = $"🎵 {item.Title}";
                ApplyEqToDecks();
            }
            else TxtEqSong.Text = "Master EQ";

            player.SetAgcEnabled(deck == 1 ? _settings.AgcP1Enabled : _settings.AgcP2Enabled);
            player.LoadAsync(item.FilePath, _settings.MasterDeviceId, autoPlay, targetDev, default, crossfadeSec);
            if (deck == 1) WfP1?.LoadFileAsync(item.FilePath); else WfP2?.LoadFileAsync(item.FilePath);
            if (autoPlay) ApplyFadeIn(deck, crossfadeSec > 0.1 ? crossfadeSec : -1.0);

            if (deck == 1) TxtP1Title.Text = item.Title; else TxtP2Title.Text = item.Title;
            RefreshHotCuesUi(deck); RefreshLoopUi(deck);

            string pathKey = item.FilePath.ToLowerInvariant();
            if (_settings.TrackBpmCache.TryGetValue(pathKey, out double cachedBpm))
            { item.Bpm = cachedBpm; if (deck == 1) _p1BaseBpm = cachedBpm; else _p2BaseBpm = cachedBpm; UpdateDeckBpmLabel(deck); }
            else
            {
                if (deck == 1) _p1BaseBpm = null; else _p2BaseBpm = null; UpdateDeckBpmLabel(deck);
                string fp = item.FilePath;
                Task.Delay(1500).ContinueWith(_ =>
                {
                    if ((deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) != fp) return;
                    var bpm = BpmDetector.Detect(fp);
                    if (bpm.HasValue)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            _settings.TrackBpmCache[fp.ToLowerInvariant()] = bpm.Value;
                            item.Bpm = bpm.Value;
                            if ((deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) == fp)
                            {
                                if (deck == 1) _p1BaseBpm = bpm.Value; else _p2BaseBpm = bpm.Value;
                                UpdateDeckBpmLabel(deck);
                            }
                        }));
                    }
                });
            }

            if (autoPlay)
            {
                RecordHistory(item.Title, $"P{deck}", item.FilePath);
                if (_settings.MainBgOnTrackChange) AdvanceBg(false);
            }
            UpdateRowStates();
            if (_activeTab == "all" || _activeTab == "fav") CenterItemInListBox(LstPlaylist, item);
            UpdateNowPlaying();
        }

        private void RecordHistory(string title, string source, string path)
        {
            _settings.History.Insert(0, new HistoryEntry { Time = DateTime.Now.ToString("HH:mm"), Source = source, Title = title, FilePath = path });
            if (_settings.History.Count > 200) _settings.History.RemoveRange(200, _settings.History.Count - 200);
            UpdateTabCounts(); if (_activeTab == "history") RefreshPlaylistView();
        }

        private void StepDeck(int deck, int dir)
        {
            if (_allTracks.Count == 0) return;
            double xf = GetManualSingleDeckCrossfadeSec(deck);
            if (dir > 0) { var next = PickNextTrack(deck, false); if (next != null) LoadTrackOnDeck(deck, next, true, xf); return; }
            int idx = _allTracks.FindIndex(t => t.FilePath == (deck == 1 ? _p1 : _p2).CurrentFile);
            LoadTrackOnDeck(deck, _allTracks[idx > 0 ? idx - 1 : _allTracks.Count - 1], true, xf);
        }
        private void ToggleDeckPlay(int deck)
        {
            var player = deck == 1 ? _p1 : _p2;
            if (string.IsNullOrEmpty(player.CurrentFile)) { var first = PickNextTrack(deck, false); if (first != null) LoadTrackOnDeck(deck, first, true); return; }
            if (player.IsPlaying) player.Pause(); else { ApplyFadeIn(deck); player.Play(); }
            UpdateNowPlaying();
        }

        private void BtnP1Play_Click(object sender, RoutedEventArgs e) => ToggleDeckPlay(1);
        private void BtnP1Stop_Click(object sender, RoutedEventArgs e) { _p1FadeTimer?.Stop(); _p1SingleMixTriggeredFile = ""; _p1.Stop(); UpdateNowPlaying(); }
        private void BtnP1Prev_Click(object sender, RoutedEventArgs e) => StepDeck(1, -1);
        private void BtnP1Next_Click(object sender, RoutedEventArgs e) => StepDeck(1, 1);
        private void SldP1Seek_MouseUp(object sender, MouseButtonEventArgs e) => _p1.Seek(SldP1Seek.Value / 1000.0);
        private void BtnP2Play_Click(object sender, RoutedEventArgs e) => ToggleDeckPlay(2);
        private void BtnP2Stop_Click(object sender, RoutedEventArgs e) { _p2FadeTimer?.Stop(); _p2SingleMixTriggeredFile = ""; _p2.Stop(); UpdateNowPlaying(); }
        private void BtnP2Prev_Click(object sender, RoutedEventArgs e) => StepDeck(2, -1);
        private void BtnP2Next_Click(object sender, RoutedEventArgs e) => StepDeck(2, 1);
        private void SldP2Seek_MouseUp(object sender, MouseButtonEventArgs e) => _p2.Seek(SldP2Seek.Value / 1000.0);

        // ---------------- P3 JINGLES + ATTACHED PLAYLIST ----------------
        private void BtnP3Add_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Multiselect = true, Filter = "Fișiere Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma" }; if (dlg.ShowDialog() == true) AddJinglePaths(dlg.FileNames, true); }
        private void BtnP3AddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Selectează dosarul cu jingle-uri P3" };
            if (dlg.ShowDialog() == true) { try { AddJinglePaths(Directory.EnumerateFiles(dlg.FolderName, "*.*", SearchOption.AllDirectories).Where(f => AudioExts.Contains(Path.GetExtension(f))), true); } catch { } }
        }
        private void BtnP3Save_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8|JSON Playlist|*.json", FileName = $"Jingles_DJ_GOP_{DateTime.Now:yyyy-MM-dd}.m3u8" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_jingles.Select(j => j.FilePath).ToList(), new JsonSerializerOptions { WriteIndented = true }));
                else { var lines = new List<string> { "#EXTM3U" }; lines.AddRange(_jingles.Select(j => j.FilePath)); File.WriteAllLines(dlg.FileName, lines); }
                SetStatus($"💾 Lista Jingles salvată ({_jingles.Count}).");
            }
            catch { }
        }
        private void AddJinglePaths(IEnumerable<string> paths, bool shouldSave)
        {
            if (paths == null) return;
            var existing = new HashSet<string>(_jingles.Select(j => j.FilePath), StringComparer.OrdinalIgnoreCase);
            foreach (var p in paths.ToList())
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p) || existing.Contains(p)) continue;
                existing.Add(p);
                _jingles.Add(new TrackItem { FilePath = p, Title = Path.GetFileNameWithoutExtension(p), Extension = Path.GetExtension(p).TrimStart('.').ToUpperInvariant() });
            }
            RefreshJinglesView(); UpdateTabCounts();
            if (_activeTab == "jingles") RefreshPlaylistView();
            if (shouldSave) SaveSettings();
        }
        private void RefreshJinglesView()
        {
            string q = (TxtP3Search?.Text ?? "").Trim();
            IEnumerable<TrackItem> src = _jingles;
            if (!string.IsNullOrEmpty(q)) src = src.Where(j => j.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            if (_p3SortBy == "name_asc") src = src.OrderBy(j => j.Title, StringComparer.CurrentCultureIgnoreCase);
            else if (_p3SortBy == "name_desc") src = src.OrderByDescending(j => j.Title, StringComparer.CurrentCultureIgnoreCase);

            _visibleJingles.Clear();
            int idx = 1;
            foreach (var j in src) { j.DisplayIndex = $"J{idx:00}"; _visibleJingles.Add(j); idx++; }
            UpdateJingleRowStates();
        }
        private void UpdateJingleRowStates()
        {
            if (_pulsingP3 != null && _pulsingP3.FilePath != _p3.CurrentFile) { _pulsingP3.PulseOpacity = 0; _pulsingP3 = null; }
            foreach (var j in _jingles)
            {
                bool activeJ = _p3.IsPlaying && j.FilePath == _p3.CurrentFile;
                if (activeJ) _pulsingP3 = j;
                j.RowState = activeJ ? "CUE" : "";
                int qp = _settings.JingleQueuePaths.FindIndex(p => string.Equals(p, j.FilePath, StringComparison.OrdinalIgnoreCase));
                j.QueueBadge = qp >= 0 ? $"#{qp + 1}" : "⏭+";
                if (!activeJ && j.PulseOpacity > 0) j.PulseOpacity = 0;
            }
        }
        private void BtnP3ToggleList_Click(object sender, RoutedEventArgs e)
        {
            _settings.JingleListExpanded = !_settings.JingleListExpanded;
            ApplyJingleListVisibility(); SaveSettings();
        }
        private void ApplyJingleListVisibility()
        {
            P3ListWrap.Visibility = _settings.JingleListExpanded ? Visibility.Visible : Visibility.Collapsed;
            BtnP3ToggleList.Content = _settings.JingleListExpanded ? "▲ Listă" : "▼ Listă";
        }
        private void BtnP3Clear_Click(object sender, RoutedEventArgs e) { _p3.Stop(); _jingles.Clear(); _settings.JingleQueuePaths.Clear(); _jingleIndex = -1; TxtP3Title.Text = "Pregătit"; RefreshJinglesView(); UpdateTabCounts(); if (_activeTab == "jingles") RefreshPlaylistView(); SaveSettings(); }
        private void PlayNextJingle()
        {
            while (_settings.JingleQueuePaths.Count > 0)
            {
                string qp = _settings.JingleQueuePaths[0]; _settings.JingleQueuePaths.RemoveAt(0);
                var found = _jingles.FirstOrDefault(j => string.Equals(j.FilePath, qp, StringComparison.OrdinalIgnoreCase));
                UpdateJingleRowStates(); SaveSettings();
                if (found != null) { PlayJingleItem(found); return; }
            }
            if (_jingles.Count == 0) return;
            if (_settings.JingleRandom && _jingles.Count > 1) { int r = _rng.Next(_jingles.Count); if (r == _jingleIndex) r = (r + 1) % _jingles.Count; _jingleIndex = r; }
            else _jingleIndex = (_jingleIndex + 1) % _jingles.Count;
            PlayJingleItem(_jingles[_jingleIndex]);
        }
        private void PlayJingleItem(TrackItem j)
        {
            if (j == null || !File.Exists(j.FilePath)) return;
            _jingleIndex = _jingles.IndexOf(j);
            _p3.SetAgcEnabled(_settings.AgcP3Enabled);
            _p3.LoadAsync(j.FilePath, _settings.MasterDeviceId, true, _settings.P3DeviceId);
            _p3.UpdateEq(_settings.EqBands, _settings.EqEnabled);
            TxtP3Title.Text = $"⚡ {j.Title}";
            RecordHistory(j.Title, "P3", j.FilePath);
            if (_settings.P3BgOnTrackChange) AdvanceBg(true);
            UpdateCrossfaderAndDucking();
            UpdateJingleRowStates();
            CenterItemInListBox(LstP3Jingles, j);
            if (_activeTab == "jingles") CenterItemInListBox(LstPlaylist, j);
            UpdateNowPlaying();
        }
        private void BtnP3Play_Click(object sender, RoutedEventArgs e) => PlayNextJingle();
        private void BtnP3Stop_Click(object sender, RoutedEventArgs e) { _p3.Stop(); TxtP3Title.Text = "Oprit"; UpdateCrossfaderAndDucking(); UpdateJingleRowStates(); UpdateNowPlaying(); }
        private void BtnP3Auto_Click(object sender, RoutedEventArgs e) { _settings.JingleAutoEnabled = !_settings.JingleAutoEnabled; BtnP3Auto.Content = _settings.JingleAutoEnabled ? "⏱ Auto: ON" : "⏱ Auto: OFF"; BtnP3Auto.Foreground = _settings.JingleAutoEnabled ? (Brush)FindResource("AccentOrange") : (Brush)FindResource("TextMain"); SaveSettings(); }
        private void TxtP3Interval_TextChanged(object sender, TextChangedEventArgs e) { if (!_isInitializing && int.TryParse(TxtP3Interval.Text, out int v)) { _settings.JingleIntervalMin = Math.Clamp(v, 1, 60); _jingleRemainingSec = _settings.JingleIntervalMin * 60; TxtP3Countdown.Text = FmtMmSs(TimeSpan.FromSeconds(_jingleRemainingSec)); SaveSettings(); } }
        private void BtnP3Order_Click(object sender, RoutedEventArgs e) { _settings.JingleRandom = !_settings.JingleRandom; BtnP3Order.Content = _settings.JingleRandom ? "🔀Rnd" : "🔁Ord"; SaveSettings(); }
        private void BtnP3Duck_Click(object sender, RoutedEventArgs e) { _settings.JingleDuckEnabled = !_settings.JingleDuckEnabled; BtnP3Duck.Foreground = _settings.JingleDuckEnabled ? (Brush)FindResource("AccentCyan") : (Brush)FindResource("TextMuted"); UpdateCrossfaderAndDucking(); SaveSettings(); }
        private void LstP3Jingles_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (LstP3Jingles.SelectedItem is TrackItem j) PlayJingleItem(j); }
        private void BtnJinglePlayRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem j) PlayJingleItem(j); }
        private void BtnJingleQueue_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem j) { _settings.JingleQueuePaths.Add(j.FilePath); UpdateJingleRowStates(); SaveSettings(); SetStatus($"⏭ Jingle în Urmează: {j.Title}"); } }
        private void BtnJingleDelRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem j) { _jingles.Remove(j); _settings.JingleQueuePaths.RemoveAll(p => string.Equals(p, j.FilePath, StringComparison.OrdinalIgnoreCase)); RefreshJinglesView(); UpdateTabCounts(); if (_activeTab == "jingles") RefreshPlaylistView(); SaveSettings(); } }

        // ---------------- EQUALIZER ----------------
        private void BuildEqUi()
        {
            EqPresetsGrid.Children.Clear();
            for (int s = 0; s < 5; s++)
            {
                var slot = _settings.EqSlots[s];
                var g = new Grid { Margin = new Thickness(1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var btnLoad = new Button { Style = (Style)FindResource("PillBtn"), Content = slot.Name, FontSize = 8, Padding = new Thickness(2) };
                btnLoad.Click += (sender, e) => { for (int b = 0; b < 10; b++) _eqSliders[b].Value = slot.Bands[b]; ApplyEqToDecks(); };
                var btnSave = new Button { Style = (Style)FindResource("PillBtn"), Content = "💾", FontSize = 8, Padding = new Thickness(2), Foreground = (Brush)FindResource("AccentAmber") };
                btnSave.Click += (sender, e) => { Array.Copy(_settings.EqBands, slot.Bands, 10); SaveSettings(); SetStatus($"💾 EQ salvat în {slot.Name}"); };
                Grid.SetColumn(btnSave, 1); g.Children.Add(btnLoad); g.Children.Add(btnSave);
                EqPresetsGrid.Children.Add(g);
            }

            EqGrid.Children.Clear();
            for (int i = 0; i < 10; i++)
            {
                int idx = i;
                var cell = new Border { Background = (Brush)FindResource("BgDeep"), BorderBrush = (Brush)FindResource("BorderStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(1) };
                var root = new Grid();
                var meter = new EqBandMeter { IsHitTestVisible = false, Opacity = 0.60 };
                _eqMeters[idx] = meter; root.Children.Add(meter);

                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var lblDb = new TextBlock { Text = "0", FontFamily = new FontFamily("Consolas"), FontSize = 7, Foreground = Brushes.LightSkyBlue, HorizontalAlignment = HorizontalAlignment.Center };
                var sld = new Slider { Orientation = Orientation.Vertical, Minimum = -12, Maximum = 12, Value = _settings.EqBands[idx], Height = 60, HorizontalAlignment = HorizontalAlignment.Center };
                var btnP = new Button { Content = "+", FontSize = 8, Padding = new Thickness(0), Height = 12, Width = 20, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
                var btnM = new Button { Content = "-", FontSize = 8, Padding = new Thickness(0), Height = 12, Width = 20, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
                btnP.Click += (s, e) => sld.Value = Math.Min(12, sld.Value + 1);
                btnM.Click += (s, e) => sld.Value = Math.Max(-12, sld.Value - 1);
                sld.ValueChanged += (s, e) => { int val = (int)Math.Round(e.NewValue); _settings.EqBands[idx] = val; lblDb.Text = val > 0 ? $"+{val}" : val.ToString(); if (!_updatingEqUi) ApplyEqToDecks(); };
                var lblFreq = new TextBlock { Text = EqualizerSampleProvider.Labels[idx], FontFamily = new FontFamily("Consolas"), FontSize = 7, Foreground = Brushes.LightGray, HorizontalAlignment = HorizontalAlignment.Center };
                _eqSliders[idx] = sld;
                sp.Children.Add(btnP); sp.Children.Add(lblDb); sp.Children.Add(sld); sp.Children.Add(lblFreq); sp.Children.Add(btnM);
                root.Children.Add(sp); cell.Child = root; EqGrid.Children.Add(cell);
            }
            UpdateEqButtonUi();
        }
        private void BtnEqPower_Click(object sender, RoutedEventArgs e) { _settings.EqEnabled = !_settings.EqEnabled; UpdateEqButtonUi(); ApplyEqToDecks(); SaveSettings(); }
        private void BtnEqFlat_Click(object sender, RoutedEventArgs e) { for (int i = 0; i < 10; i++) _eqSliders[i].Value = 0; ApplyEqToDecks(); SaveSettings(); }
        private void BtnEqSaveSong_Click(object sender, RoutedEventArgs e)
        {
            string fp = _p1.IsPlaying ? _p1.CurrentFile : (_p2.IsPlaying ? _p2.CurrentFile : _p1.CurrentFile);
            if (string.IsNullOrEmpty(fp)) return;
            string name = Path.GetFileNameWithoutExtension(fp);
            _settings.TrackEqPresets[name.ToLowerInvariant()] = (float[])_settings.EqBands.Clone();
            TxtEqSong.Text = $"🎵 {name}"; SaveSettings(); SetStatus($"💾 EQ salvat pentru: {name}");
        }
        private void UpdateEqButtonUi() { BtnEqPower.Content = _settings.EqEnabled ? "⏻ EQ: ON" : "⏻ EQ: OFF"; BtnEqPower.Foreground = _settings.EqEnabled ? (Brush)FindResource("AccentCyan") : (Brush)FindResource("TextMain"); }
        private void ApplyEqToDecks() { _p1.UpdateEq(_settings.EqBands, _settings.EqEnabled); _p2.UpdateEq(_settings.EqBands, _settings.EqEnabled); _p3.UpdateEq(_settings.EqBands, _settings.EqEnabled); _mixerWindow?.SetMasterEqFromHost(_settings.EqBands, _settings.EqEnabled); }

        // ---------------- PADS (24) ----------------
        private void BuildPadsUi()
        {
            PadsGrid.Children.Clear(); _pads.Clear();
            for (int i = 0; i < 24; i++)
            {
                int idx = i; string key = i < 8 ? $"F{i + 1}" : $"P{i + 1:00}";
                var pad = new PadItem { Index = idx, KeyLabel = key, Label = _settings.PadLabels.TryGetValue(idx, out var lbl) ? lbl : DefaultPadLabels[idx], FilePath = _settings.PadPaths.TryGetValue(idx, out var pth) ? pth : "" };
                _pads.Add(pad);
                var cell = new Grid { Margin = new Thickness(1.5) };
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var btn = new Button { Style = (Style)FindResource("PillBtn"), Height = 26, FontSize = 9, AllowDrop = true, Content = $"{key} · {pad.Label}", BorderBrush = pad.HasAudio ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("BorderStrong"), ToolTip = "Click: Redă | Click dreapta sau trage fișier: Încarcă audio" };
                btn.DragOver += Drop_DragOver;
                btn.Drop += (s, ev) =>
                {
                    string dropped = GetFirstDroppedAudio(ev.Data);
                    if (!string.IsNullOrEmpty(dropped))
                    {
                        pad.FilePath = dropped;
                        pad.Label = Path.GetFileNameWithoutExtension(dropped);
                        if (pad.Label.Length > 11) pad.Label = pad.Label.Substring(0, 11) + "…";
                        _settings.PadPaths[idx] = pad.FilePath; _settings.PadLabels[idx] = pad.Label;
                        btn.Content = $"{key} · {pad.Label}"; btn.BorderBrush = (Brush)FindResource("AccentEmerald"); SaveSettings();
                        SetStatus($"📻 Pad {key} actualizat prin Drag & Drop.");
                    }
                    ev.Handled = true;
                };
                btn.Click += (s, e) => TriggerPad(pad);
                btn.MouseRightButtonUp += (s, e) =>
                {
                    var dlg = new OpenFileDialog { Filter = "Fișiere Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma" };
                    if (dlg.ShowDialog() == true)
                    {
                        pad.FilePath = dlg.FileName; pad.Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                        if (pad.Label.Length > 11) pad.Label = pad.Label.Substring(0, 11) + "…";
                        _settings.PadPaths[idx] = pad.FilePath; _settings.PadLabels[idx] = pad.Label;
                        btn.Content = $"{key} · {pad.Label}"; btn.BorderBrush = (Brush)FindResource("AccentEmerald"); SaveSettings();
                    }
                };

                var btnCue = new Button { Style = (Style)FindResource("PillBtn"), Height = 26, Width = 20, Padding = new Thickness(0), Margin = new Thickness(1, 0, 0, 0), FontSize = 8, Content = "🎧", Foreground = (Brush)FindResource("AccentAmber"), ToolTip = $"Pre-ascultare Pad {key}" };
                btnCue.Click += (s, e) => PreviewAudioFile(pad.FilePath, $"Pad {key}");
                Grid.SetColumn(btn, 0); Grid.SetColumn(btnCue, 1);
                cell.Children.Add(btn); cell.Children.Add(btnCue);
                PadsGrid.Children.Add(cell);
            }
        }
        private void TriggerPad(PadItem pad)
        {
            if (string.IsNullOrEmpty(pad.FilePath) || !File.Exists(pad.FilePath)) { SetStatus($"Pad {pad.KeyLabel} gol. Click dreapta pentru a alege un sunet."); return; }
            var p = new NativeDeckPlayer(_spectrum); p.SetVolume(_settings.PadsVolume); p.SetAgcEnabled(_settings.AgcPadsEnabled);
            p.PlaybackStarted += () => Dispatcher.BeginInvoke(new Action(UpdateNowPlaying));
            p.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => { _activePads.Remove(p); UpdateNowPlaying(); Task.Run(() => p.Dispose()); }));
            p.LoadAsync(pad.FilePath, _settings.MasterDeviceId, true, _settings.PadsDeviceId); _activePads.Add(p);
        }
        private void BtnStopPads_Click(object sender, RoutedEventArgs e) => StopAllPads();
        private void StopAllPads() { foreach (var p in _activePads.ToList()) p.Dispose(); _activePads.Clear(); }

        // ---------------- PLAYLIST ----------------
        private void TabAll_Click(object sender, RoutedEventArgs e) { _activeTab = "all"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabFav_Click(object sender, RoutedEventArgs e) { _activeTab = "fav"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabQueue_Click(object sender, RoutedEventArgs e) { _activeTab = "queue"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabHistory_Click(object sender, RoutedEventArgs e) { _activeTab = "history"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabJingles_Click(object sender, RoutedEventArgs e) { _activeTab = "jingles"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }

        private void UpdateTabCounts()
        {
            TabAll.Content = $"Toate ({_allTracks.Count})";
            TabFav.Content = $"★ Fav ({_allTracks.Count(t => t.IsFavorite)})";
            TabQueue.Content = $"⏭ Urmează ({_settings.PriorityQueuePaths.Count})";
            TabHistory.Content = $"Istoric ({_settings.History.Count})";
            TabJingles.Content = $"Jingles ({_jingles.Count})";
            TxtP3Count.Text = $"({_jingles.Count})";
            var def = (Brush)FindResource("BorderStrong");
            TabAll.BorderBrush = _activeTab == "all" ? (Brush)FindResource("AccentCyan") : def;
            TabFav.BorderBrush = _activeTab == "fav" ? (Brush)FindResource("AccentAmber") : def;
            TabQueue.BorderBrush = _activeTab == "queue" ? (Brush)FindResource("AccentAmber") : def;
            TabHistory.BorderBrush = _activeTab == "history" ? (Brush)FindResource("AccentCyan") : def;
            TabJingles.BorderBrush = _activeTab == "jingles" ? (Brush)FindResource("AccentAmber") : def;
        }

        private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbSort.SelectedItem is ComboBoxItem ci) { _settings.SortBy = ci.Tag?.ToString() ?? "added"; RefreshPlaylistView(); SaveSettings(); } }
        private void BtnAddFiles_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Multiselect = true, Filter = "Fișiere Audio|*.mp3;*.wav;*.flac;*.ogg;*.opus;*.m4a;*.aac;*.wma;*.webm;*.aiff;*.aif" }; if (dlg.ShowDialog() == true) AddTrackPaths(dlg.FileNames, true); }
        private void BtnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Selectează dosarul cu muzică" };
            if (dlg.ShowDialog() == true) { try { AddTrackPaths(Directory.EnumerateFiles(dlg.FolderName, "*.*", SearchOption.AllDirectories).Where(f => AudioExts.Contains(Path.GetExtension(f))), true); } catch { } }
        }
        private void BtnImportPlaylist_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "Liste Redare|*.m3u8;*.m3u;*.pls;*.json;*.txt" };
            if (dlg.ShowDialog() != true) return;
            var paths = new List<string>();
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) { var arr = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(dlg.FileName)); if (arr != null) paths.AddRange(arr); }
                else
                {
                    foreach (var raw in File.ReadAllLines(dlg.FileName))
                    {
                        var line = raw.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("[")) continue;
                        if (line.StartsWith("File", StringComparison.OrdinalIgnoreCase) && line.Contains("=")) line = line.Substring(line.IndexOf('=') + 1).Trim();
                        else if (line.StartsWith("Title", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Length", StringComparison.OrdinalIgnoreCase)) continue;
                        paths.Add(line);
                    }
                }
            }
            catch { }
            AddTrackPaths(paths, true);
        }
        private void BtnSavePlaylist_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8|JSON Playlist|*.json", FileName = $"Playlist_DJ_GOP_{DateTime.Now:yyyy-MM-dd}.m3u8" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_allTracks.Select(t => t.FilePath).ToList(), new JsonSerializerOptions { WriteIndented = true }));
                else { var lines = new List<string> { "#EXTM3U" }; lines.AddRange(_allTracks.Select(t => t.FilePath)); File.WriteAllLines(dlg.FileName, lines); }
                SetStatus($"💾 Playlist salvat ({_allTracks.Count} piese).");
            }
            catch { }
        }

        private void AddTrackPaths(IEnumerable<string> paths, bool shouldSave)
        {
            if (paths == null) return;
            var favSet = new HashSet<string>(_settings.FavoritePaths ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var existing = new HashSet<string>(_allTracks.Select(t => t.FilePath), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var p in paths.ToList())
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p) || !AudioExts.Contains(Path.GetExtension(p)) || existing.Contains(p)) continue;
                existing.Add(p);
                double? bpm = _settings.TrackBpmCache.TryGetValue(p.ToLowerInvariant(), out double b) ? b : null;
                _allTracks.Add(new TrackItem { FilePath = p, Title = Path.GetFileNameWithoutExtension(p), Extension = Path.GetExtension(p).TrimStart('.').ToUpperInvariant(), IsFavorite = favSet.Contains(p), Bpm = bpm });
                added++;
            }
            UpdateTabCounts(); RefreshPlaylistView();
            if (shouldSave) SaveSettings();
            if (added > 0 && shouldSave) SetStatus($"✅ Adăugate {added} piese.");
        }

        private void BtnClearPlaylist_Click(object sender, RoutedEventArgs e) { _allTracks.Clear(); _settings.PriorityQueuePaths.Clear(); UpdateTabCounts(); RefreshPlaylistView(); SaveSettings(); }
        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) { BtnSearchClear.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Collapsed : Visibility.Visible; RefreshPlaylistView(); }
        private void BtnSearchClear_Click(object sender, RoutedEventArgs e) { TxtSearch.Text = ""; }

        private void RefreshPlaylistView()
        {
            string q = (TxtSearch?.Text ?? "").Trim();
            _visibleTracks.Clear();
            if (_activeTab == "queue")
            {
                for (int i = 0; i < _settings.PriorityQueuePaths.Count; i++)
                { var t = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, _settings.PriorityQueuePaths[i], StringComparison.OrdinalIgnoreCase)); if (t != null) { t.DisplayIndex = $"#{i + 1}"; _visibleTracks.Add(t); } }
                UpdateRowStates(); return;
            }
            if (_activeTab == "history")
            {
                foreach (var h in _settings.History) _visibleTracks.Add(new TrackItem { DisplayIndex = h.Time, Title = $"[{h.Source}] {h.Title}", FilePath = h.FilePath, Extension = "" });
                return;
            }
            IEnumerable<TrackItem> src = _activeTab == "jingles" ? _jingles : (_activeTab == "fav" ? _allTracks.Where(t => t.IsFavorite) : _allTracks);
            if (!string.IsNullOrEmpty(q)) src = src.Where(t => t.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            if (_settings.SortBy == "name_asc") src = src.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase);
            else if (_settings.SortBy == "name_desc") src = src.OrderByDescending(t => t.Title, StringComparer.CurrentCultureIgnoreCase);
            else if (_settings.SortBy == "bpm_asc") src = src.OrderBy(t => t.Bpm ?? 9999);
            else if (_settings.SortBy == "bpm_desc") src = src.OrderByDescending(t => t.Bpm ?? 0);

            int idx = 1;
            foreach (var t in src) { t.DisplayIndex = idx.ToString("00"); _visibleTracks.Add(t); idx++; }
            UpdateRowStates();
        }

        private void UpdateRowStates()
        {
            var qList = _activeTab == "jingles" ? _settings.JingleQueuePaths : _settings.PriorityQueuePaths;
            var qMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < qList.Count; i++)
                if (!qMap.ContainsKey(qList[i])) qMap[qList[i]] = i + 1;

            if (_pulsingP1 != null && _pulsingP1.FilePath != _p1.CurrentFile) { _pulsingP1.PulseOpacity = 0; _pulsingP1 = null; }
            if (_pulsingP2 != null && _pulsingP2.FilePath != _p2.CurrentFile) { _pulsingP2.PulseOpacity = 0; _pulsingP2 = null; }
            foreach (var t in _visibleTracks)
            {
                string nextState = (!string.IsNullOrEmpty(_cueActivePath) && t.FilePath == _cueActivePath) ? "CUE"
                    : (t.FilePath == _p1.CurrentFile ? "P1" : (t.FilePath == _p2.CurrentFile ? "P2" : ""));
                if (t.FilePath == _p1.CurrentFile) _pulsingP1 = t;
                if (t.FilePath == _p2.CurrentFile) _pulsingP2 = t;
                if (t.RowState != nextState) t.RowState = nextState;
                string nextBadge = qMap.TryGetValue(t.FilePath ?? "", out int qp) ? $"#{qp}" : "⏭+";
                if (t.QueueBadge != nextBadge) t.QueueBadge = nextBadge;
                if (nextState == "" && t.PulseOpacity > 0) t.PulseOpacity = 0;
            }
        }

        private void StopCue() { _cuePlayer.Stop(); _cueActivePath = ""; UpdateRowStates(); }
        private void BtnRowCue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not TrackItem t) return;
            if (_cuePlayer.IsPlaying && _cueActivePath == t.FilePath) { StopCue(); SetStatus("⏹ Pre-ascultare oprită."); return; }
            _cueActivePath = t.FilePath;
            _cuePlayer.SetVolume(_settings.PlaylistVolume);
            _cuePlayer.LoadAsync(t.FilePath, _settings.MasterDeviceId, true, _settings.PlaylistDeviceId);
            UpdateRowStates(); SetStatus($"🎧 Pre-ascultare: {t.Title}");
        }
        private void BtnStopCue_Click(object sender, RoutedEventArgs e) => StopCue();

        private void BtnRowQueue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not TrackItem t) return;
            if (_activeTab == "jingles") { _settings.JingleQueuePaths.Add(t.FilePath); UpdateJingleRowStates(); }
            else _settings.PriorityQueuePaths.Add(t.FilePath);
            UpdateTabCounts(); UpdateRowStates(); SaveSettings();
            SetStatus($"⏭ Adăugat în Urmează: {t.Title}");
        }
        private void LstPlaylist_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LstPlaylist.SelectedItem is not TrackItem item) return;
            if (_activeTab == "jingles") PlayJingleItem(item);
            else { int d = _settings.TargetDeck == 2 ? 2 : 1; LoadTrackOnDeck(d, item, true, GetManualSingleDeckCrossfadeSec(d)); }
        }
        private void BtnRowP1_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem t) LoadTrackOnDeck(1, t, true, GetManualSingleDeckCrossfadeSec(1)); }
        private void BtnRowP2_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem t) LoadTrackOnDeck(2, t, true, GetManualSingleDeckCrossfadeSec(2)); }
        private void BtnRowFav_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem t) { t.IsFavorite = !t.IsFavorite; UpdateTabCounts(); if (_activeTab == "fav") RefreshPlaylistView(); SaveSettings(); } }
        private void BtnRowDel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not TrackItem t) return;
            if (_activeTab == "jingles") { _jingles.Remove(t); RefreshJinglesView(); }
            else if (_activeTab == "queue") _settings.PriorityQueuePaths.Remove(t.FilePath);
            else { _allTracks.Remove(t); _settings.PriorityQueuePaths.RemoveAll(p => string.Equals(p, t.FilePath, StringComparison.OrdinalIgnoreCase)); }
            UpdateTabCounts(); RefreshPlaylistView(); SaveSettings();
        }

        // ---------------- UI TIMER (ORGAN, EQ, PULSES, LOOP, AUTO-MIX, P3 TIMER) ----------------
        private void UiTimer_Tick(object sender, EventArgs e)
        {
            TxtClock.Text = DateTime.Now.ToString("HH:mm:ss");
            bool anyPlaying = _p1.IsPlaying || _p2.IsPlaying || _p3.IsPlaying || _activePads.Any(p => p.IsPlaying);
            _spectrum.Update(anyPlaying);

            if (_settings.ShowLightOrgan)
            {
                MainLightOrgan.RenderFrame();
                TxtBass.Text = $"{Math.Round(_spectrum.Bass * 100)}%";
                TxtMid.Text = $"{Math.Round(_spectrum.Mid * 100)}%";
                TxtHigh.Text = $"{Math.Round(_spectrum.High * 100)}%";
            }
            if (_settings.ShowEqPanel)
                for (int b = 0; b < 10; b++) _eqMeters[b]?.SetValues(_spectrum.EqBands[b], _spectrum.EqPeaks[b], _settings.EqOrganMode);

            UpdateDeckUi(1, _p1, CardP1, BtnP1Play, TxtP1Cur, TxtP1Rem, SldP1Seek, VuP1, _p1Accent);
            UpdateDeckUi(2, _p2, CardP2, BtnP2Play, TxtP2Cur, TxtP2Rem, SldP2Seek, VuP2, _p2Accent);

            // Sync ducking immediately whenever P3 transitions Playing <-> Stopped
            bool p3Now = _p3.IsPlaying;
            if (p3Now != _lastP3PlayingState)
            {
                _lastP3PlayingState = p3Now;
                UpdateCrossfaderAndDucking();
                UpdateJingleRowStates();
            }

            // P3 Jingles pulse (cached brushes, zero FindResource per tick)
            if (_p3.IsPlaying) ApplyPanelPulse(P3Panel, _p3Accent, _p3.VuPeak);
            else if (P3Panel.BorderBrush != _p3IdleBorderBrush) { P3Panel.BorderBrush = _p3IdleBorderBrush; P3Panel.Background = _brBgPanel; }

            // O(1) pulse on only the active rows (no 1400+ item loop 25x/sec!)
            if (_pulsingP1 != null)
            {
                if (_p1.IsPlaying && _pulsingP1.FilePath == _p1.CurrentFile) { _pulsingP1.PulseBrush = _p1PulseBrush; _pulsingP1.PulseOpacity = Math.Clamp(0.08 + _p1.VuPeak * 0.42, 0.08, 0.50); }
                else if (_pulsingP1.PulseOpacity > 0) _pulsingP1.PulseOpacity = 0;
            }
            if (_pulsingP2 != null)
            {
                if (_p2.IsPlaying && _pulsingP2.FilePath == _p2.CurrentFile) { _pulsingP2.PulseBrush = _p2PulseBrush; _pulsingP2.PulseOpacity = Math.Clamp(0.08 + _p2.VuPeak * 0.42, 0.08, 0.50); }
                else if (_pulsingP2.PulseOpacity > 0) _pulsingP2.PulseOpacity = 0;
            }
            if (_pulsingP3 != null)
            {
                if (_p3.IsPlaying && _pulsingP3.FilePath == _p3.CurrentFile) { _pulsingP3.PulseBrush = _p3PulseBrush; _pulsingP3.PulseOpacity = Math.Clamp(0.10 + _p3.VuPeak * 0.45, 0.10, 0.55); }
                else if (_pulsingP3.PulseOpacity > 0) _pulsingP3.PulseOpacity = 0;
            }



            _secTickCounter++;
            if (_secTickCounter >= 25)
            {
                _secTickCounter = 0;
                if (_settings.JingleAutoEnabled && _jingles.Count > 0 && !_p3.IsPlaying)
                {
                    _jingleRemainingSec = Math.Max(0, _jingleRemainingSec - 1);
                    TxtP3Countdown.Text = FmtMmSs(TimeSpan.FromSeconds(_jingleRemainingSec));
                    if (_jingleRemainingSec <= 0) { _jingleRemainingSec = _settings.JingleIntervalMin * 60; PlayNextJingle(); }
                }
                if (_settings.MainBgIntervalMin > 0 && _settings.MainBgPlaylist.Count > 1)
                {
                    _mainBgRemainingSec = Math.Max(0, _mainBgRemainingSec - 1);
                    if (TxtMainBgCountdown != null) TxtMainBgCountdown.Text = FmtHhMmSs(_mainBgRemainingSec);
                    if (_mainBgRemainingSec <= 0) { _mainBgRemainingSec = _settings.MainBgIntervalMin * 60; AdvanceBg(false); }
                }
                if (_settings.P3BgIntervalMin > 0 && _settings.P3BgPlaylist.Count > 1)
                {
                    _p3BgRemainingSec = Math.Max(0, _p3BgRemainingSec - 1);
                    if (TxtP3BgCountdown != null) TxtP3BgCountdown.Text = FmtHhMmSs(_p3BgRemainingSec);
                    if (_p3BgRemainingSec <= 0) { _p3BgRemainingSec = _settings.P3BgIntervalMin * 60; AdvanceBg(true); }
                }
                if (AudioMixerBusManager.IsRecording)
                {
                    TxtRecTime.Text = FmtMmSs(AudioMixerBusManager.RecordingElapsed);
                }
                UpdateRecSpaceLabel();
                CheckScheduledEvents();
                UpdateNowPlaying();
                if (_sleepEndUtc.HasValue)
                {
                    var rem = _sleepEndUtc.Value - DateTime.UtcNow;
                    if (rem <= TimeSpan.Zero) { _sleepEndUtc = null; TxtSleepBadge.Text = ""; CmbSleep.SelectedIndex = 0; FadeOutDeck(1, 3.0); FadeOutDeck(2, 3.0); _p3.Stop(); }
                    else TxtSleepBadge.Text = FmtMmSs(rem);
                }
            }
        }

        private static void ApplyPanelPulse(Border card, Color accent, float pk)
        {
            byte alpha = (byte)Math.Clamp(120 + pk * 135, 120, 255);
            var bdCol = Color.FromArgb(alpha, accent.R, accent.G, accent.B);
            if (card.BorderBrush is SolidColorBrush bdBrush && !bdBrush.IsFrozen) bdBrush.Color = bdCol;
            else card.BorderBrush = new SolidColorBrush(bdCol);

            byte bgA = (byte)Math.Clamp(16 + pk * 30, 16, 46);
            var bgCol = Color.FromRgb(
                (byte)(17 + accent.R * bgA / 255),
                (byte)(22 + accent.G * bgA / 255),
                (byte)(39 + accent.B * bgA / 255));
            if (card.Background is SolidColorBrush bgBrush && !bgBrush.IsFrozen) bgBrush.Color = bgCol;
            else card.Background = new SolidColorBrush(bgCol);
        }

        private void UpdateDeckUi(int deck, NativeDeckPlayer p, Border card, Button playBtn, TextBlock curTxt, TextBlock remTxt, Slider seek, ProgressBar vu, Color accent)
        {
            playBtn.Content = p.IsPlaying ? "⏸ Pauză" : "▶ Play";
            var cur = p.CurrentTime; var tot = p.TotalTime; var rem = tot > cur ? tot - cur : TimeSpan.Zero;
            curTxt.Text = FmtMmSs(cur); remTxt.Text = $"-{FmtMmSs(rem)}";
            remTxt.Foreground = (p.IsPlaying && tot.TotalSeconds > 20 && rem.TotalSeconds <= 15) ? Brushes.OrangeRed : Brushes.SlateGray;
            if (tot.TotalSeconds > 0)
            {
                double frac = cur.TotalSeconds / tot.TotalSeconds;
                if (!seek.IsMouseCaptureWithin) seek.Value = frac * 1000.0;
                (deck == 1 ? WfP1 : WfP2)?.SetProgress(frac);
                if (!string.IsNullOrEmpty(p.CurrentFile) && _settings.TrackHotCues.TryGetValue(p.CurrentFile.ToLowerInvariant(), out var hc))
                    (deck == 1 ? WfP1 : WfP2)?.SetHotCues(hc, tot.TotalSeconds);
            }
            float pk = p.VuPeak; vu.Value = Math.Min(100, pk * 100);

            if (p.IsPlaying)
            {
                bool lAct = deck == 1 ? _p1LoopActive : _p2LoopActive;
                var lIn = deck == 1 ? _p1LoopIn : _p2LoopIn;
                var lOut = deck == 1 ? _p1LoopOut : _p2LoopOut;
                if (lAct && lIn.HasValue && lOut.HasValue && cur.TotalSeconds >= lOut.Value) p.SeekSeconds(lIn.Value);
                ApplyPanelPulse(card, accent, pk);
                if (_settings.AutoMixSeconds > 0 && !_autoMixActive && tot.TotalSeconds > _settings.AutoMixSeconds + 2 && rem.TotalSeconds <= _settings.AutoMixSeconds)
                {
                    if (_settings.MixMode == "both")
                        StartAutoMix(deck);
                    else if ((_settings.MixMode == "p1" && deck == 1) || (_settings.MixMode == "p2" && deck == 2))
                    {
                        string curF = p.CurrentFile ?? "";
                        string lastTrig = deck == 1 ? _p1SingleMixTriggeredFile : _p2SingleMixTriggeredFile;
                        if (!string.IsNullOrEmpty(curF) && !string.Equals(curF, lastTrig, StringComparison.OrdinalIgnoreCase))
                        {
                            if (deck == 1) _p1SingleMixTriggeredFile = curF; else _p2SingleMixTriggeredFile = curF;
                            StartSingleDeckMix(deck);
                        }
                    }
                }
            }
            else if (card.BorderBrush != _brBorderSubtle) { card.BorderBrush = _brBorderSubtle; card.Background = _brBgPanel; }
        }

        private void BtnAutoTitle_Click(object sender, RoutedEventArgs e) { _settings.AutoTitleEnabled = !_settings.AutoTitleEnabled; BtnAutoTitle.Content = _settings.AutoTitleEnabled ? "🎵 Auto-Titlu: ON" : "🎵 Auto-Titlu: OFF"; if (_settings.AutoTitleEnabled) UpdateNowPlaying(); SaveSettings(); }

        private readonly object _nowPlayingLock = new object();

        private void UpdateNowPlaying()
        {
            if (!_settings.AutoTitleEnabled) return;
            string title = "";
            var activePad = _activePads.LastOrDefault(p => p.IsPlaying && !string.IsNullOrEmpty(p.CurrentFile));

            if (_p3.IsPlaying && !string.IsNullOrEmpty(_p3.CurrentFile))
                title = Path.GetFileNameWithoutExtension(_p3.CurrentFile);
            else if (activePad != null)
                title = Path.GetFileNameWithoutExtension(activePad.CurrentFile);
            else if (_p1.IsPlaying && _p2.IsPlaying)
            {
                bool useP2 = _settings.CrossfaderEnabled && _crossfaderPos > 50.0;
                string f = useP2 ? _p2.CurrentFile : _p1.CurrentFile;
                if (!string.IsNullOrEmpty(f)) title = Path.GetFileNameWithoutExtension(f);
            }
            else if (_p1.IsPlaying && !string.IsNullOrEmpty(_p1.CurrentFile))
                title = Path.GetFileNameWithoutExtension(_p1.CurrentFile);
            else if (_p2.IsPlaying && !string.IsNullOrEmpty(_p2.CurrentFile))
                title = Path.GetFileNameWithoutExtension(_p2.CurrentFile);

            if (string.IsNullOrWhiteSpace(title) || title == _lastWrittenTitle) return;
            _lastWrittenTitle = title;
            string toWrite = title;
            Task.Run(() =>
            {
                lock (_nowPlayingLock)
                {
                    try
                    {
                        string tmp = Path.Combine(_appDataDir, "now_playing.tmp");
                        string dst = Path.Combine(_appDataDir, "now_playing.txt");
                        File.WriteAllText(tmp, toWrite);
                        File.Move(tmp, dst, true);
                    }
                    catch { }
                }
            });
        }

        // ---------------- PLAYLIST & P3 BACKGROUNDS (SLIDESHOW + STATIC + GIF) ----------------
        private bool _updatingBgUi;

        private static string FmtHhMmSs(int totalSec)
        {
            if (totalSec < 0) totalSec = 0;
            int h = totalSec / 3600;
            int m = (totalSec % 3600) / 60;
            int s = totalSec % 60;
            return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
        }

        private void ApplyPlaylistBackground()
        {
            if (PlaylistBgImage == null) return;
            if (_settings.MainBgPlaylist.Count == 0 && _settings.PlaylistBgPaths != null && _settings.PlaylistBgPaths.Count > 0)
            {
                foreach (var kv in _settings.PlaylistBgPaths)
                {
                    if (kv.Key != "p3" && !string.IsNullOrEmpty(kv.Value) && File.Exists(kv.Value) && !_settings.MainBgPlaylist.Contains(kv.Value))
                        _settings.MainBgPlaylist.Add(kv.Value);
                }
                if (_settings.MainBgPlaylist.Count > 0 && _settings.MainBgIndex < 0) _settings.MainBgIndex = 0;
            }

            string path = "";
            if (_settings.MainBgPlaylist.Count > 0 && _settings.MainBgIndex >= 0)
            {
                if (_settings.MainBgIndex >= _settings.MainBgPlaylist.Count) _settings.MainBgIndex = 0;
                path = _settings.MainBgPlaylist[_settings.MainBgIndex];
            }

            string fit = string.IsNullOrEmpty(_settings.MainBgFit) ? "UniformToFill" : _settings.MainBgFit;
            double op = Math.Clamp(_settings.MainBgOpacity, 0.0, 1.0);

            PlaylistBgImage.FadeEnabled = _settings.MainBgFadeEnabled;
            PlaylistBgImage.StretchMode = (fit == "Uniform") ? Stretch.Uniform : Stretch.UniformToFill;
            PlaylistBgImage.BgOpacity = op;
            PlaylistBgImage.LoadImage(path, true);

            _updatingBgUi = true;
            if (BtnMainBgOverlay != null) BtnMainBgOverlay.Content = $"🖼️ Listă Poze ({_settings.MainBgPlaylist.Count})";
            if (BtnMainBgOnSong != null)
            {
                BtnMainBgOnSong.Content = _settings.MainBgOnTrackChange ? "🎵 Cu piesa: ON" : "🎵 Cu piesa: OFF";
                BtnMainBgOnSong.Foreground = _settings.MainBgOnTrackChange ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            }
            if (BtnMainBgOrder != null) BtnMainBgOrder.Content = _settings.MainBgRandom ? "🔀 Pe sărite" : "🔁 La rând";
            if (BtnPlaylistBgFit != null)
            {
                bool fill = fit != "Uniform";
                BtnPlaylistBgFit.Content = fill ? "⤢ Umple: ON" : "⤡ Umple: OFF";
                BtnPlaylistBgFit.Foreground = fill ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            }
            if (BtnMainBgFade != null)
            {
                BtnMainBgFade.Content = _settings.MainBgFadeEnabled ? "✨ Fade: ON" : "✨ Fade: OFF";
                BtnMainBgFade.Foreground = _settings.MainBgFadeEnabled ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            }
            if (SldPlaylistBgOp != null) SldPlaylistBgOp.Value = Math.Round(op * 100);
            if (TxtPlaylistBgOp != null) TxtPlaylistBgOp.Text = $"{Math.Round(op * 100)}%";
            if (CmbMainBgTimer != null) SelectByTag(CmbMainBgTimer, _settings.MainBgIntervalMin.ToString());
            if (_mainBgRemainingSec <= 0 && _settings.MainBgIntervalMin > 0) _mainBgRemainingSec = _settings.MainBgIntervalMin * 60;
            if (TxtMainBgCountdown != null) TxtMainBgCountdown.Text = (_settings.MainBgIntervalMin > 0 && _settings.MainBgPlaylist.Count > 1) ? FmtHhMmSs(_mainBgRemainingSec) : "";
            _updatingBgUi = false;
            RefreshBgList(false);
        }

        private void ApplyP3Background()
        {
            if (P3BgImage == null) return;
            if (_settings.P3BgPlaylist.Count == 0 && _settings.PlaylistBgPaths != null && _settings.PlaylistBgPaths.TryGetValue("p3", out var leg) && !string.IsNullOrEmpty(leg) && File.Exists(leg))
            {
                _settings.P3BgPlaylist.Add(leg);
                _settings.P3BgIndex = 0;
            }

            string path = "";
            if (_settings.P3BgPlaylist.Count > 0 && _settings.P3BgIndex >= 0)
            {
                if (_settings.P3BgIndex >= _settings.P3BgPlaylist.Count) _settings.P3BgIndex = 0;
                path = _settings.P3BgPlaylist[_settings.P3BgIndex];
            }

            string fit = string.IsNullOrEmpty(_settings.P3BgFit) ? "UniformToFill" : _settings.P3BgFit;
            double op = Math.Clamp(_settings.P3BgOpacity, 0.0, 1.0);

            P3BgImage.FadeEnabled = _settings.P3BgFadeEnabled;
            P3BgImage.StretchMode = (fit == "Uniform") ? Stretch.Uniform : Stretch.UniformToFill;
            P3BgImage.BgOpacity = op;
            P3BgImage.LoadImage(path, false);

            _updatingBgUi = true;
            if (BtnP3BgOverlay != null) BtnP3BgOverlay.Content = $"🖼️ Poze P3 ({_settings.P3BgPlaylist.Count})";
            if (BtnP3BgOnSong != null)
            {
                BtnP3BgOnSong.Content = _settings.P3BgOnTrackChange ? "🎵 Cu jingle: ON" : "🎵 Cu jingle: OFF";
                BtnP3BgOnSong.Foreground = _settings.P3BgOnTrackChange ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            }
            if (BtnP3BgOrder != null) BtnP3BgOrder.Content = _settings.P3BgRandom ? "🔀 Sărite" : "🔁 Rând";
            if (BtnP3BgFit != null)
            {
                bool fill = fit != "Uniform";
                BtnP3BgFit.Content = fill ? "⤢ Umple: ON" : "⤡ Umple: OFF";
                BtnP3BgFit.Foreground = fill ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            }
            if (BtnP3BgFade != null)
            {
                BtnP3BgFade.Content = _settings.P3BgFadeEnabled ? "✨ Fade: ON" : "✨ Fade: OFF";
                BtnP3BgFade.Foreground = _settings.P3BgFadeEnabled ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            }
            if (SldP3BgOp != null) SldP3BgOp.Value = Math.Round(op * 100);
            if (TxtP3BgOp != null) TxtP3BgOp.Text = $"{Math.Round(op * 100)}%";
            if (CmbP3BgTimer != null) SelectByTag(CmbP3BgTimer, _settings.P3BgIntervalMin.ToString());
            if (_p3BgRemainingSec <= 0 && _settings.P3BgIntervalMin > 0) _p3BgRemainingSec = _settings.P3BgIntervalMin * 60;
            if (TxtP3BgCountdown != null) TxtP3BgCountdown.Text = (_settings.P3BgIntervalMin > 0 && _settings.P3BgPlaylist.Count > 1) ? FmtHhMmSs(_p3BgRemainingSec) : "";
            _updatingBgUi = false;
            RefreshBgList(true);
        }

        private void RefreshBgList(bool isP3)
        {
            var src = isP3 ? _settings.P3BgPlaylist : _settings.MainBgPlaylist;
            var dst = isP3 ? _p3BgItems : _mainBgItems;
            int activeIdx = isP3 ? _settings.P3BgIndex : _settings.MainBgIndex;
            dst.Clear();
            for (int i = 0; i < src.Count; i++)
            {
                string p = src[i];
                dst.Add(new BgImageItem
                {
                    FilePath = p,
                    Title = Path.GetFileNameWithoutExtension(p),
                    Extension = Path.GetExtension(p).TrimStart('.').ToUpperInvariant(),
                    DisplayIndex = $"{i + 1:00}",
                    IsActive = (i == activeIdx)
                });
            }
        }

        private void AdvanceBg(bool isP3)
        {
            var list = isP3 ? _settings.P3BgPlaylist : _settings.MainBgPlaylist;
            if (list.Count == 0) return;
            bool rnd = isP3 ? _settings.P3BgRandom : _settings.MainBgRandom;
            int cur = isP3 ? _settings.P3BgIndex : _settings.MainBgIndex;
            int next;
            if (list.Count == 1) next = 0;
            else if (rnd) { next = _rng.Next(list.Count); if (next == cur) next = (next + 1) % list.Count; }
            else next = (cur + 1) % list.Count;

            if (isP3) { _settings.P3BgIndex = next; ApplyP3Background(); }
            else { _settings.MainBgIndex = next; ApplyPlaylistBackground(); }
            SaveSettings();
        }

        private void AddBgPaths(bool isP3, IEnumerable<string> paths)
        {
            var list = isP3 ? _settings.P3BgPlaylist : _settings.MainBgPlaylist;
            var existing = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var p in paths)
            {
                if (!File.Exists(p) || !ImageExts.Contains(Path.GetExtension(p)) || existing.Contains(p)) continue;
                existing.Add(p);
                list.Add(p);
                added++;
            }
            if (added > 0)
            {
                if (isP3 && _settings.P3BgIndex < 0) _settings.P3BgIndex = 0;
                if (!isP3 && _settings.MainBgIndex < 0) _settings.MainBgIndex = 0;
                if (isP3) ApplyP3Background(); else ApplyPlaylistBackground();
                SaveSettings();
                SetStatus($"🖼️ Adăugate {added} imagini în lista {(isP3 ? "P3" : "Playlist")}.");
            }
        }

        private void BtnMainBgOverlay_Click(object sender, RoutedEventArgs e)
        {
            MainBgOverlay.Visibility = MainBgOverlay.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (MainBgOverlay.Visibility == Visibility.Visible) RefreshBgList(false);
        }
        private void BtnMainBgOnSong_Click(object sender, RoutedEventArgs e) { _settings.MainBgOnTrackChange = !_settings.MainBgOnTrackChange; ApplyPlaylistBackground(); SaveSettings(); }
        private void BtnMainBgNext_Click(object sender, RoutedEventArgs e) => AdvanceBg(false);
        private void BtnMainBgOrder_Click(object sender, RoutedEventArgs e) { _settings.MainBgRandom = !_settings.MainBgRandom; ApplyPlaylistBackground(); SaveSettings(); }
        private void BtnMainBgAddFiles_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Multiselect = true, Filter = PlaylistBackgroundControl.FileDialogFilter }; if (dlg.ShowDialog() == true) AddBgPaths(false, dlg.FileNames); }
        private void BtnMainBgAddFolder_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFolderDialog { Title = "Selectează dosarul cu poze / GIF-uri" }; if (dlg.ShowDialog() == true) { try { AddBgPaths(false, Directory.EnumerateFiles(dlg.FolderName, "*.*", SearchOption.AllDirectories)); } catch { } } }
        private void BtnMainBgReset_Click(object sender, RoutedEventArgs e) { _settings.MainBgIndex = -1; PlaylistBgImage.LoadImage("", true); RefreshBgList(false); SaveSettings(); }
        private void BtnMainBgClear_Click(object sender, RoutedEventArgs e) { _settings.MainBgPlaylist.Clear(); _settings.MainBgIndex = -1; _mainBgRemainingSec = 0; ApplyPlaylistBackground(); SaveSettings(); }
        private void CmbMainBgTimer_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _updatingBgUi || CmbMainBgTimer.SelectedItem is not ComboBoxItem ci) return;
            if (int.TryParse(ci.Tag?.ToString(), out int mins)) { _settings.MainBgIntervalMin = mins; _mainBgRemainingSec = mins * 60; TxtMainBgCountdown.Text = (mins > 0 && _settings.MainBgPlaylist.Count > 1) ? FmtHhMmSs(_mainBgRemainingSec) : ""; SaveSettings(); }
        }
        private void BtnMainBgShowRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is BgImageItem item) { _settings.MainBgIndex = _settings.MainBgPlaylist.IndexOf(item.FilePath); ApplyPlaylistBackground(); SaveSettings(); } }
        private void LstMainBg_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (LstMainBg.SelectedItem is BgImageItem item) { _settings.MainBgIndex = _settings.MainBgPlaylist.IndexOf(item.FilePath); ApplyPlaylistBackground(); SaveSettings(); } }
        private void BtnMainBgDelRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is BgImageItem item) { int idx = _settings.MainBgPlaylist.IndexOf(item.FilePath); if (idx >= 0) { _settings.MainBgPlaylist.RemoveAt(idx); if (_settings.MainBgIndex >= _settings.MainBgPlaylist.Count) _settings.MainBgIndex = _settings.MainBgPlaylist.Count - 1; ApplyPlaylistBackground(); SaveSettings(); } } }
        private void BtnPlaylistBgFit_Click(object sender, RoutedEventArgs e) { _settings.MainBgFit = _settings.MainBgFit == "Uniform" ? "UniformToFill" : "Uniform"; ApplyPlaylistBackground(); SaveSettings(); }
        private void BtnMainBgFade_Click(object sender, RoutedEventArgs e) { _settings.MainBgFadeEnabled = !_settings.MainBgFadeEnabled; ApplyPlaylistBackground(); SaveSettings(); }
        private void SldPlaylistBgOp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (_isInitializing || _updatingBgUi) return; _settings.MainBgOpacity = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0); if (PlaylistBgImage != null) PlaylistBgImage.BgOpacity = _settings.MainBgOpacity; if (TxtPlaylistBgOp != null) TxtPlaylistBgOp.Text = $"{Math.Round(e.NewValue)}%"; SaveSettings(); }

        private void BtnP3BgOverlay_Click(object sender, RoutedEventArgs e)
        {
            P3BgOverlay.Visibility = P3BgOverlay.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (P3BgOverlay.Visibility == Visibility.Visible) RefreshBgList(true);
        }
        private void BtnP3BgOnSong_Click(object sender, RoutedEventArgs e) { _settings.P3BgOnTrackChange = !_settings.P3BgOnTrackChange; ApplyP3Background(); SaveSettings(); }
        private void BtnP3BgNext_Click(object sender, RoutedEventArgs e) => AdvanceBg(true);
        private void BtnP3BgOrder_Click(object sender, RoutedEventArgs e) { _settings.P3BgRandom = !_settings.P3BgRandom; ApplyP3Background(); SaveSettings(); }
        private void BtnP3BgAddFiles_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Multiselect = true, Filter = PlaylistBackgroundControl.FileDialogFilter }; if (dlg.ShowDialog() == true) AddBgPaths(true, dlg.FileNames); }
        private void BtnP3BgAddFolder_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFolderDialog { Title = "Selectează dosarul cu poze P3" }; if (dlg.ShowDialog() == true) { try { AddBgPaths(true, Directory.EnumerateFiles(dlg.FolderName, "*.*", SearchOption.AllDirectories)); } catch { } } }
        private void BtnP3BgClear_Click(object sender, RoutedEventArgs e) { _settings.P3BgPlaylist.Clear(); _settings.P3BgIndex = -1; _p3BgRemainingSec = 0; ApplyP3Background(); SaveSettings(); }
        private void CmbP3BgTimer_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _updatingBgUi || CmbP3BgTimer.SelectedItem is not ComboBoxItem ci) return;
            if (int.TryParse(ci.Tag?.ToString(), out int mins)) { _settings.P3BgIntervalMin = mins; _p3BgRemainingSec = mins * 60; TxtP3BgCountdown.Text = (mins > 0 && _settings.P3BgPlaylist.Count > 1) ? FmtHhMmSs(_p3BgRemainingSec) : ""; SaveSettings(); }
        }
        private void BtnP3BgShowRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is BgImageItem item) { _settings.P3BgIndex = _settings.P3BgPlaylist.IndexOf(item.FilePath); ApplyP3Background(); SaveSettings(); } }
        private void LstP3Bg_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (LstP3Bg.SelectedItem is BgImageItem item) { _settings.P3BgIndex = _settings.P3BgPlaylist.IndexOf(item.FilePath); ApplyP3Background(); SaveSettings(); } }
        private void BtnP3BgDelRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is BgImageItem item) { int idx = _settings.P3BgPlaylist.IndexOf(item.FilePath); if (idx >= 0) { _settings.P3BgPlaylist.RemoveAt(idx); if (_settings.P3BgIndex >= _settings.P3BgPlaylist.Count) _settings.P3BgIndex = _settings.P3BgPlaylist.Count - 1; ApplyP3Background(); SaveSettings(); } } }
        private void BtnP3BgFit_Click(object sender, RoutedEventArgs e) { _settings.P3BgFit = _settings.P3BgFit == "Uniform" ? "UniformToFill" : "Uniform"; ApplyP3Background(); SaveSettings(); }
        private void BtnP3BgFade_Click(object sender, RoutedEventArgs e) { _settings.P3BgFadeEnabled = !_settings.P3BgFadeEnabled; ApplyP3Background(); SaveSettings(); }
        private void SldP3BgOp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (_isInitializing || _updatingBgUi) return; _settings.P3BgOpacity = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0); if (P3BgImage != null) P3BgImage.BgOpacity = _settings.P3BgOpacity; if (TxtP3BgOp != null) TxtP3BgOp.Text = $"{Math.Round(e.NewValue)}%"; SaveSettings(); }

        // ---------------- SETTINGS (BUG FIXED: NO SAVE DURING INIT!) ----------------
        private void RestoreStateToUi()
        {
            ColLeft.Width = new GridLength(Math.Clamp(_settings.LeftColumnWidth, 320, 780));
            RowOrgan.Height = new GridLength(_settings.ShowLightOrgan ? Math.Clamp(_settings.OrganHeight, 75, 420) : 0);
            MixerHost.Height = Math.Clamp(_settings.MicListHeight, 160, 850);
            PlaylistBoxWrap.Height = Math.Clamp(_settings.PlaylistHeight, 140, 950);
            P3ListBoxWrap.Height = Math.Clamp(_settings.JingleListHeight, 70, 600);

            SldP1Vol.Value = _settings.P1Volume * 100; SldP2Vol.Value = _settings.P2Volume * 100;
            SldP3Vol.Value = _settings.P3Volume * 100; SldPadsVol.Value = _settings.PadsVolume * 100;
            SldPlaylistVol.Value = _settings.PlaylistVolume * 100;

            CmbOrganMode.SelectedIndex = Math.Clamp(_settings.LightOrganMode, 0, OrganBrushes.ModeNames.Length - 1);
            MainLightOrgan.Mode = CmbOrganMode.SelectedIndex;
            CmbEqOrganMode.SelectedIndex = Math.Clamp(_settings.EqOrganMode, 0, OrganBrushes.ModeNames.Length - 1);

            TxtP3Interval.Text = _settings.JingleIntervalMin.ToString();
            _jingleRemainingSec = _settings.JingleIntervalMin * 60;
            TxtP3Countdown.Text = FmtMmSs(TimeSpan.FromSeconds(_jingleRemainingSec));
            BtnP3Auto.Content = _settings.JingleAutoEnabled ? "⏱ Auto: ON" : "⏱ Auto: OFF";
            BtnP3Auto.Foreground = _settings.JingleAutoEnabled ? (Brush)FindResource("AccentOrange") : (Brush)FindResource("TextMain");
            BtnP3Order.Content = _settings.JingleRandom ? "🔀Rnd" : "🔁Ord";
            BtnP3Duck.Foreground = _settings.JingleDuckEnabled ? (Brush)FindResource("AccentCyan") : (Brush)FindResource("TextMuted");
            _xfInfoText = _settings.AutoMixSeconds > 0 ? $"Auto-Mix ({_settings.AutoMixSeconds}s)" : "Manual";
            SelectByTag(CmbSort, _settings.SortBy);
            CmbSleep.SelectedIndex = 0;

            BtnAutoTitle.Content = _settings.AutoTitleEnabled ? "🎵 Auto-Titlu: ON" : "🎵 Auto-Titlu: OFF";
            UpdateDeckFlagUi(); ApplyDrawerVisibility(); ApplyJingleListVisibility();
            ApplyPlaylistBackground();
            ApplyP3Background();
            EnsureDefaultShortcuts();
            ApplyAllAgc();
            UpdateRecUi();

            // Copy lists before restoring so nothing can mutate them!
            var savedJingles = (_settings.JinglePaths ?? new List<string>()).ToList();
            var savedPlaylist = (_settings.PlaylistPaths ?? new List<string>()).ToList();
            AddJinglePaths(savedJingles, false);
            AddTrackPaths(savedPlaylist, false);
        }

        private static void SelectByTag(ComboBox cmb, string tag)
        {
            foreach (ComboBoxItem ci in cmb.Items) if (ci.Tag?.ToString() == tag) { cmb.SelectedItem = ci; return; }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private void LoadSettings()
        {
            try
            {
                string pathV4 = Path.Combine(_appDataDir, "settings_native_v4.json");
                string pathV3 = Path.Combine(_appDataDir, "settings_native_v3.json");
                string chosen = File.Exists(pathV4) ? pathV4 : (File.Exists(pathV3) ? pathV3 : null);
                if (chosen != null)
                {
                    var loaded = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(chosen));
                    if (loaded != null) _settings = loaded;
                }
            }
            catch { }
        }

        // ---------------- v5.0: PREVIEW, AGC, REC, P3 SEARCH/SORT, BG JSON, SCHEDULER, SHORTCUTS ----------------
        private void PreviewAudioFile(string filePath, string label)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) { SetStatus($"⚠️ {label} nu are fișier audio valid."); return; }
            if (_cuePlayer.IsPlaying && string.Equals(_cueActivePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                StopCue();
                SetStatus("⏹ Pre-ascultare oprită.");
                return;
            }
            _cueActivePath = filePath;
            _cuePlayer.SetVolume(_settings.PlaylistVolume);
            _cuePlayer.LoadAsync(filePath, _settings.MasterDeviceId, true, _settings.PlaylistDeviceId);
            UpdateRowStates();
            SetStatus($"🎧 Pre-ascultare: {label}");
        }

        private void BtnJingleCue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is TrackItem j) PreviewAudioFile(j.FilePath, j.Title);
        }

        private void TxtP3Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            BtnP3SearchClear.Visibility = string.IsNullOrEmpty(TxtP3Search.Text) ? Visibility.Collapsed : Visibility.Visible;
            RefreshJinglesView();
        }
        private void BtnP3SearchClear_Click(object sender, RoutedEventArgs e) => TxtP3Search.Text = "";
        private void BtnP3Sort_Click(object sender, RoutedEventArgs e)
        {
            _p3SortBy = _p3SortBy == "added" ? "name_asc" : (_p3SortBy == "name_asc" ? "name_desc" : "added");
            BtnP3Sort.Content = _p3SortBy == "added" ? "⇅ Ordine" : (_p3SortBy == "name_asc" ? "⇅ A→Z" : "⇅ Z→A");
            RefreshJinglesView();
        }

        private void ApplyAllAgc()
        {
            var em = (Brush)FindResource("AccentEmerald");
            var mt = (Brush)FindResource("TextMuted");
            AudioMixerBusManager.SetMasterAgc(_settings.AgcMasterEnabled, _settings.MasterDeviceId);
            _p1.SetAgcEnabled(_settings.AgcP1Enabled);
            _p2.SetAgcEnabled(_settings.AgcP2Enabled);
            _p3.SetAgcEnabled(_settings.AgcP3Enabled);
            foreach (var p in _activePads) p.SetAgcEnabled(_settings.AgcPadsEnabled);

            if (BtnMasterAgc != null) { BtnMasterAgc.Content = _settings.AgcMasterEnabled ? "⚡ AGC: ON" : "⚡ AGC: OFF"; BtnMasterAgc.Foreground = _settings.AgcMasterEnabled ? em : mt; }
            if (BtnP1Agc != null) { BtnP1Agc.Content = _settings.AgcP1Enabled ? "AGC:ON" : "AGC"; BtnP1Agc.Foreground = _settings.AgcP1Enabled ? em : mt; }
            if (BtnP2Agc != null) { BtnP2Agc.Content = _settings.AgcP2Enabled ? "AGC:ON" : "AGC"; BtnP2Agc.Foreground = _settings.AgcP2Enabled ? em : mt; }
            if (BtnP3Agc != null) { BtnP3Agc.Content = _settings.AgcP3Enabled ? "AGC:ON" : "AGC"; BtnP3Agc.Foreground = _settings.AgcP3Enabled ? em : mt; }
            if (BtnPadsAgc != null) { BtnPadsAgc.Content = _settings.AgcPadsEnabled ? "AGC:ON" : "AGC"; BtnPadsAgc.Foreground = _settings.AgcPadsEnabled ? em : mt; }
        }
        private void BtnMasterAgc_Click(object sender, RoutedEventArgs e) { _settings.AgcMasterEnabled = !_settings.AgcMasterEnabled; ApplyAllAgc(); SaveSettings(); }
        private void BtnP1Agc_Click(object sender, RoutedEventArgs e) { _settings.AgcP1Enabled = !_settings.AgcP1Enabled; ApplyAllAgc(); SaveSettings(); }
        private void BtnP2Agc_Click(object sender, RoutedEventArgs e) { _settings.AgcP2Enabled = !_settings.AgcP2Enabled; ApplyAllAgc(); SaveSettings(); }
        private void BtnP3Agc_Click(object sender, RoutedEventArgs e) { _settings.AgcP3Enabled = !_settings.AgcP3Enabled; ApplyAllAgc(); SaveSettings(); }
        private void BtnPadsAgc_Click(object sender, RoutedEventArgs e) { _settings.AgcPadsEnabled = !_settings.AgcPadsEnabled; ApplyAllAgc(); SaveSettings(); }

        private string GetEffectiveRecFolder()
        {
            if (!string.IsNullOrWhiteSpace(_settings.RecFolderPath)) return _settings.RecFolderPath;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "DJ_GOP_Recordings");
        }

        private string FormatFreeSpace(string folderPath)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(folderPath));
                if (string.IsNullOrEmpty(root)) return "";
                var di = new DriveInfo(root);
                if (!di.IsReady) return "";
                double gb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                return gb >= 100 ? $"{gb:0} GB liber" : $"{gb:0.0} GB liber";
            }
            catch { return ""; }
        }

        private void UpdateRecSpaceLabel()
        {
            if (TxtRecSpace == null) return;
            TxtRecSpace.Text = FormatFreeSpace(GetEffectiveRecFolder());
        }

        private void UpdateRecUi()
        {
            if (BtnRec == null) return;
            bool rec = AudioMixerBusManager.IsRecording;
            BtnRec.Content = rec ? "⏹ STOP REC" : "⏺ REC";
            BtnRec.Foreground = rec ? Brushes.Red : (Brush)FindResource("AccentRose");
            BtnRec.BorderBrush = rec ? Brushes.Red : (Brush)FindResource("BorderStrong");
            if (!rec && TxtRecTime != null) TxtRecTime.Text = "";
            UpdateRecSpaceLabel();
        }

        private void BtnRec_Click(object sender, RoutedEventArgs e)
        {
            if (AudioMixerBusManager.IsRecording)
            {
                AudioMixerBusManager.StopMasterRecording();
                UpdateRecUi();
                return;
            }
            string folder = GetEffectiveRecFolder();
            try { Directory.CreateDirectory(folder); } catch { }
            bool mp3 = string.Equals(_settings.RecFormat, "mp3", StringComparison.OrdinalIgnoreCase);
            string ext = mp3 ? "mp3" : "wav";
            string file = Path.Combine(folder, $"Emisie_DJ_GOP_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.{ext}");
            if (AudioMixerBusManager.StartMasterRecording(_settings.MasterDeviceId, file, mp3))
            {
                SetStatus($"⏺ Înregistrare Master pornită ({ext.ToUpperInvariant()}): {folder}");
            }
            else
            {
                SetStatus("⚠️ Nu s-a putut porni înregistrarea Master.");
            }
            UpdateRecUi();
        }

        private void BtnRecSettings_Click(object sender, RoutedEventArgs e)
        {
            var win = new Window
            {
                Title = "Setări Înregistrare Master (REC)",
                Width = 480, Height = 210, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
                Background = new SolidColorBrush(Color.FromRgb(11, 17, 32)), Foreground = Brushes.White, ResizeMode = ResizeMode.NoResize
            };
            var sp = new StackPanel { Margin = new Thickness(14) };
            var txtPath = new TextBlock { Text = $"Folder: {GetEffectiveRecFolder()}", TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
            var txtFree = new TextBlock { Text = $"Spațiu disponibil pe partiție: {FormatFreeSpace(GetEffectiveRecFolder())}", Foreground = Brushes.LightGreen, FontWeight = FontWeights.Bold, FontSize = 11, Margin = new Thickness(0, 0, 0, 10) };

            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var btnPick = new Button { Content = "📁 Alege Folder Salvare...", Style = (Style)FindResource("PillBtn"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
            btnPick.Click += (s, ev) =>
            {
                var dlg = new OpenFolderDialog { Title = "Selectează folderul pentru înregistrări" };
                if (dlg.ShowDialog() == true)
                {
                    _settings.RecFolderPath = dlg.FolderName;
                    txtPath.Text = $"Folder: {GetEffectiveRecFolder()}";
                    txtFree.Text = $"Spațiu disponibil pe partiție: {FormatFreeSpace(GetEffectiveRecFolder())}";
                    UpdateRecSpaceLabel(); SaveSettings();
                }
            };
            var btnOpen = new Button { Content = "📂 Deschide Folder", Style = (Style)FindResource("PillBtn"), Padding = new Thickness(10, 4, 10, 4) };
            btnOpen.Click += (s, ev) => { try { string f = GetEffectiveRecFolder(); Directory.CreateDirectory(f); Process.Start(new ProcessStartInfo(f) { UseShellExecute = true }); } catch { } };
            row1.Children.Add(btnPick); row1.Children.Add(btnOpen);

            var row2 = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row2.Children.Add(new TextBlock { Text = "Format fișier:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 11 });
            var cmbFmt = new ComboBox { Width = 140 };
            cmbFmt.Items.Add("WAV (Calitate maximă)");
            cmbFmt.Items.Add("MP3 (192 kbps)");
            cmbFmt.SelectedIndex = string.Equals(_settings.RecFormat, "mp3", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            cmbFmt.SelectionChanged += (s, ev) => { _settings.RecFormat = cmbFmt.SelectedIndex == 1 ? "mp3" : "wav"; SaveSettings(); };
            row2.Children.Add(cmbFmt);

            sp.Children.Add(txtPath); sp.Children.Add(txtFree); sp.Children.Add(row1); sp.Children.Add(row2);
            win.Content = sp;
            win.ShowDialog();
        }

        private void ExportBgListJson(bool isP3)
        {
            var list = isP3 ? _settings.P3BgPlaylist : _settings.MainBgPlaylist;
            var dlg = new SaveFileDialog { Filter = "JSON Listă Poze|*.json", FileName = isP3 ? "Poze_P3_DJ_GOP.json" : "Poze_Playlist_DJ_GOP.json" };
            if (dlg.ShowDialog() != true) return;
            try { File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(list)); SetStatus($"💾 Listă poze exportată ({list.Count})."); } catch { }
        }
        private void ImportBgListJson(bool isP3)
        {
            var dlg = new OpenFileDialog { Filter = "JSON Listă Poze|*.json" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var arr = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(dlg.FileName));
                if (arr != null) AddBgPaths(isP3, arr);
            }
            catch { }
        }
        private void BtnMainBgExport_Click(object sender, RoutedEventArgs e) => ExportBgListJson(false);
        private void BtnMainBgImport_Click(object sender, RoutedEventArgs e) => ImportBgListJson(false);
        private void BtnP3BgExport_Click(object sender, RoutedEventArgs e) => ExportBgListJson(true);
        private void BtnP3BgImport_Click(object sender, RoutedEventArgs e) => ImportBgListJson(true);

        private void CheckScheduledEvents()
        {
            if (_settings.ScheduledEvents == null || _settings.ScheduledEvents.Count == 0) return;
            var now = DateTime.Now;
            string hhmm = now.ToString("HH:mm");
            string today = now.ToString("yyyy-MM-dd");
            string key = today + " " + hhmm;
            if (key == _lastScheduleMinute) return;
            _lastScheduleMinute = key;
            int dayBit = 1 << (int)now.DayOfWeek;

            foreach (var ev in _settings.ScheduledEvents)
            {
                if (!ev.Enabled || ev.TimeHhMm != hhmm || (ev.DaysMask & dayBit) == 0 || ev.LastTriggeredDate == today) continue;
                ev.LastTriggeredDate = today;
                if (ev.ActionType == "jingle")
                {
                    if (!string.IsNullOrEmpty(ev.TargetPath) && File.Exists(ev.TargetPath))
                        PlayJingleItem(new TrackItem { FilePath = ev.TargetPath, Title = Path.GetFileNameWithoutExtension(ev.TargetPath) });
                    else
                        PlayNextJingle();
                }
                else if (ev.ActionType == "file" && File.Exists(ev.TargetPath))
                {
                    int d = _settings.TargetDeck == 2 ? 2 : 1;
                    LoadTrackOnDeck(d, new TrackItem { FilePath = ev.TargetPath, Title = Path.GetFileNameWithoutExtension(ev.TargetPath) }, true);
                }
                else if (ev.ActionType == "playlist" && File.Exists(ev.TargetPath))
                {
                    _allTracks.Clear();
                    try
                    {
                        var lines = File.ReadAllLines(ev.TargetPath).Select(l => l.Trim()).Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith("#"));
                        AddTrackPaths(lines, true);
                    }
                    catch { }
                }
                SetStatus($"⏰ Programator executat: {ev.Label} ({ev.TimeHhMm})");
            }
        }

        private void BtnScheduler_Click(object sender, RoutedEventArgs e)
        {
            var win = new Window
            {
                Title = "⏰ Programator Orar (Scheduler)",
                Width = 560, Height = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
                Background = new SolidColorBrush(Color.FromRgb(11, 17, 32)), Foreground = Brushes.White
            };
            var grid = new Grid { Margin = new Thickness(10) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var addBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };
            var txtTime = new TextBox { Text = DateTime.Now.AddMinutes(5).ToString("HH:00"), Width = 54, Margin = new Thickness(0, 0, 4, 4), ToolTip = "Ora HH:mm" };
            var cmbType = new ComboBox { Width = 115, Margin = new Thickness(0, 0, 4, 4) };
            cmbType.Items.Add("Jingle P3"); cmbType.Items.Add("Fișier Audio"); cmbType.Items.Add("Schimbă Playlist");
            cmbType.SelectedIndex = 0;
            string pickedPath = "";
            var btnPick = new Button { Content = "📂 Alege fișier", Style = (Style)FindResource("PillBtn"), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 4, 4) };
            btnPick.Click += (s, ev) =>
            {
                var dlg = new OpenFileDialog { Filter = cmbType.SelectedIndex == 2 ? "Playlist|*.m3u8;*.m3u;*.json" : "Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a" };
                if (dlg.ShowDialog() == true) { pickedPath = dlg.FileName; btnPick.Content = Path.GetFileName(pickedPath); }
            };
            var listPanel = new StackPanel();
            void Rebuild()
            {
                listPanel.Children.Clear();
                foreach (var ev in _settings.ScheduledEvents.ToList())
                {
                    var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var chk = new CheckBox { IsChecked = ev.Enabled, Foreground = Brushes.White, Content = $"{ev.TimeHhMm}  |  [{ev.ActionType.ToUpperInvariant()}]  {ev.Label}", VerticalAlignment = VerticalAlignment.Center };
                    chk.Checked += (s, a) => { ev.Enabled = true; SaveSettings(); };
                    chk.Unchecked += (s, a) => { ev.Enabled = false; SaveSettings(); };
                    var del = new Button { Content = "✕", Style = (Style)FindResource("PillBtn"), Foreground = Brushes.LightCoral, Padding = new Thickness(6, 1, 6, 1) };
                    del.Click += (s, a) => { _settings.ScheduledEvents.Remove(ev); SaveSettings(); Rebuild(); };
                    Grid.SetColumn(del, 1); row.Children.Add(chk); row.Children.Add(del);
                    listPanel.Children.Add(row);
                }
            }
            var btnAdd = new Button { Content = "➕ Adaugă", Style = (Style)FindResource("PillBtn"), Foreground = Brushes.LightGreen, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 0, 4) };
            btnAdd.Click += (s, ev) =>
            {
                string t = txtTime.Text.Trim();
                if (!TimeSpan.TryParseExact(t, @"hh\:mm", CultureInfo.InvariantCulture, out _)) { MessageBox.Show("Introdu ora în format HH:mm (ex: 14:00)."); return; }
                string type = cmbType.SelectedIndex == 0 ? "jingle" : (cmbType.SelectedIndex == 1 ? "file" : "playlist");
                string lbl = string.IsNullOrEmpty(pickedPath) ? "Următorul Jingle P3" : Path.GetFileNameWithoutExtension(pickedPath);
                _settings.ScheduledEvents.Add(new ScheduleItem { TimeHhMm = t, ActionType = type, TargetPath = pickedPath, Label = lbl, Enabled = true });
                pickedPath = ""; btnPick.Content = "📂 Alege fișier";
                SaveSettings(); Rebuild();
            };
            addBar.Children.Add(txtTime); addBar.Children.Add(cmbType); addBar.Children.Add(btnPick); addBar.Children.Add(btnAdd);
            Grid.SetRow(addBar, 0);
            var sv = new ScrollViewer { Content = listPanel, Background = new SolidColorBrush(Color.FromRgb(2, 6, 23)), Padding = new Thickness(6) };
            Grid.SetRow(sv, 1);
            grid.Children.Add(addBar); grid.Children.Add(sv);
            win.Content = grid;
            Rebuild();
            win.ShowDialog();
        }

        private void EnsureDefaultShortcuts()
        {
            if (_settings.Shortcuts == null) _settings.Shortcuts = new Dictionary<string, string>();
            void Def(string act, string key) { if (!_settings.Shortcuts.ContainsKey(act)) _settings.Shortcuts[act] = key; }
            Def("play_target", "Space");
            Def("play_jingle", "J");
            Def("stop_pads", "Escape");
            Def("fade_p1", "Q");
            Def("fade_p2", "W");
            Def("toggle_rec", "R");
            Def("focus_search", "Ctrl+F");
            for (int i = 0; i < 8; i++) Def($"pad_{i}", $"F{i + 1}");
        }

        private static string FormatKeyGesture(KeyEventArgs e)
        {
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift || k == Key.RightShift) return "";
            var parts = new List<string>();
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            parts.Add(k.ToString());
            return string.Join("+", parts);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            string gesture = FormatKeyGesture(e);
            if (string.IsNullOrEmpty(gesture)) return;
            bool inText = Keyboard.FocusedElement is TextBox;
            if (inText && !gesture.StartsWith("Ctrl+") && !gesture.StartsWith("F")) return;

            string matched = _settings.Shortcuts?.FirstOrDefault(kv => string.Equals(kv.Value, gesture, StringComparison.OrdinalIgnoreCase)).Key;
            if (string.IsNullOrEmpty(matched)) return;

            e.Handled = true;
            if (matched == "play_target") ToggleDeckPlay(_settings.TargetDeck == 2 ? 2 : 1);
            else if (matched == "play_jingle") PlayNextJingle();
            else if (matched == "stop_pads") StopAllPads();
            else if (matched == "fade_p1") FadeOutDeck(1, _settings.FadeOutSec);
            else if (matched == "fade_p2") FadeOutDeck(2, _settings.FadeOutSec);
            else if (matched == "toggle_rec") BtnRec_Click(this, new RoutedEventArgs());
            else if (matched == "focus_search") { TxtSearch.Focus(); TxtSearch.SelectAll(); }
            else if (matched.StartsWith("pad_") && int.TryParse(matched.Substring(4), out int pi) && pi >= 0 && pi < _pads.Count) TriggerPad(_pads[pi]);
        }

        private void BtnShortcuts_Click(object sender, RoutedEventArgs e)
        {
            EnsureDefaultShortcuts();
            var win = new Window
            {
                Title = "⌨️ Scurtături de Tastatură",
                Width = 420, Height = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
                Background = new SolidColorBrush(Color.FromRgb(11, 17, 32)), Foreground = Brushes.White
            };
            var names = new Dictionary<string, string>
            {
                ["play_target"] = "Play / Pauză deck țintă", ["play_jingle"] = "Redă următorul Jingle P3",
                ["stop_pads"] = "Oprește toate Pad-urile", ["fade_p1"] = "Fade-Out P1", ["fade_p2"] = "Fade-Out P2",
                ["toggle_rec"] = "Pornește / Oprește REC", ["focus_search"] = "Căutare instant în Playlist"
            };
            for (int i = 0; i < 8; i++) names[$"pad_{i}"] = $"Pad {i + 1} (F{i + 1})";

            var sp = new StackPanel { Margin = new Thickness(12) };
            sp.Children.Add(new TextBlock { Text = "Apasă pe butonul unei taste, apoi apasă noua tastă dorită.", Foreground = Brushes.LightGray, FontSize = 10, Margin = new Thickness(0, 0, 0, 8) });
            foreach (var kv in names)
            {
                string act = kv.Key;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                row.Children.Add(new TextBlock { Text = kv.Value, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 });
                var btn = new Button { Content = _settings.Shortcuts.TryGetValue(act, out var cur) ? cur : "---", Style = (Style)FindResource("PillBtn"), Padding = new Thickness(6, 2, 6, 2) };
                btn.Click += (s, ev) =>
                {
                    btn.Content = "Apasă tasta...";
                    KeyEventHandler cap = null;
                    cap = (ws, ke) =>
                    {
                        string g = FormatKeyGesture(ke);
                        if (string.IsNullOrEmpty(g)) return;
                        ke.Handled = true;
                        win.PreviewKeyDown -= cap;
                        _settings.Shortcuts[act] = g;
                        btn.Content = g;
                        SaveSettings();
                    };
                    win.PreviewKeyDown += cap;
                };
                Grid.SetColumn(btn, 1); row.Children.Add(btn);
                sp.Children.Add(row);
            }
            win.Content = new ScrollViewer { Content = sp };
            win.ShowDialog();
        }

        // ---------------- DRAG & DROP EVERYWHERE ----------------
        private static IEnumerable<string> ExpandDroppedPaths(IDataObject data, HashSet<string> allowedExts)
        {
            var result = new List<string>();
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return result;
            if (data.GetData(DataFormats.FileDrop) is not string[] items) return result;
            foreach (var p in items)
            {
                try
                {
                    if (Directory.Exists(p))
                    {
                        foreach (var f in Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories))
                            if (allowedExts == null || allowedExts.Contains(Path.GetExtension(f))) result.Add(f);
                    }
                    else if (File.Exists(p))
                    {
                        if (allowedExts == null || allowedExts.Contains(Path.GetExtension(p))) result.Add(p);
                    }
                }
                catch { }
            }
            return result;
        }

        private static string GetFirstDroppedAudio(IDataObject data)
        {
            if (data != null && data.GetDataPresent("DjGopTrackItem") && data.GetData("DjGopTrackItem") is TrackItem ti)
                return ti.FilePath;
            return ExpandDroppedPaths(data, AudioExts).FirstOrDefault();
        }

        private void Drop_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent("DjGopTrackItem"))
                e.Effects = DragDropEffects.Copy;
            else
                e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void LstPlaylist_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _dragStartPoint = e.GetPosition(null);

        private void LstPlaylist_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            Point pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (LstPlaylist.SelectedItem is not TrackItem item || string.IsNullOrEmpty(item.FilePath)) return;
            var data = new DataObject();
            data.SetData("DjGopTrackItem", item);
            DragDrop.DoDragDrop(LstPlaylist, data, DragDropEffects.Copy);
        }

        private void LoadDroppedOnDeck(int deck, IDataObject data)
        {
            double xf = GetManualSingleDeckCrossfadeSec(deck);
            if (data.GetDataPresent("DjGopTrackItem") && data.GetData("DjGopTrackItem") is TrackItem ti)
            {
                LoadTrackOnDeck(deck, ti, true, xf);
                SetStatus($"🎯 P{deck} încărcat prin Drag & Drop: {ti.Title}");
                return;
            }
            string fp = GetFirstDroppedAudio(data);
            if (string.IsNullOrEmpty(fp)) return;
            var existing = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, fp, StringComparison.OrdinalIgnoreCase));
            var item = existing ?? new TrackItem { FilePath = fp, Title = Path.GetFileNameWithoutExtension(fp), Extension = Path.GetExtension(fp).TrimStart('.').ToUpperInvariant() };
            LoadTrackOnDeck(deck, item, true, xf);
            SetStatus($"🎯 P{deck} încărcat prin Drag & Drop: {item.Title}");
        }

        private void CardP1_Drop(object sender, DragEventArgs e) { LoadDroppedOnDeck(1, e.Data); e.Handled = true; }
        private void CardP2_Drop(object sender, DragEventArgs e) { LoadDroppedOnDeck(2, e.Data); e.Handled = true; }

        private void P3Panel_Drop(object sender, DragEventArgs e)
        {
            if (P3BgOverlay.Visibility == Visibility.Visible) return;
            var files = ExpandDroppedPaths(e.Data, AudioExts).ToList();
            if (files.Count == 0 && e.Data.GetDataPresent("DjGopTrackItem") && e.Data.GetData("DjGopTrackItem") is TrackItem ti)
                files.Add(ti.FilePath);
            if (files.Count > 0) AddJinglePaths(files, true);
            e.Handled = true;
        }

        private void Playlist_Drop(object sender, DragEventArgs e)
        {
            if (MainBgOverlay.Visibility == Visibility.Visible) return;
            var files = ExpandDroppedPaths(e.Data, AudioExts).ToList();
            if (files.Count > 0) AddTrackPaths(files, true);
            e.Handled = true;
        }

        private void TabQueue_Drop(object sender, DragEventArgs e)
        {
            var files = new List<string>();
            if (e.Data.GetDataPresent("DjGopTrackItem") && e.Data.GetData("DjGopTrackItem") is TrackItem ti)
                files.Add(ti.FilePath);
            else
                files.AddRange(ExpandDroppedPaths(e.Data, AudioExts));
            if (files.Count > 0)
            {
                AddTrackPaths(files, false);
                foreach (var f in files) _settings.PriorityQueuePaths.Add(f);
                UpdateTabCounts(); UpdateRowStates(); SaveSettings();
                SetStatus($"⏭ Adăugate {files.Count} piese în Urmează.");
            }
            e.Handled = true;
        }

        private void MainBgOverlay_Drop(object sender, DragEventArgs e)
        {
            var imgs = ExpandDroppedPaths(e.Data, ImageExts).ToList();
            if (imgs.Count > 0) AddBgPaths(false, imgs);
            e.Handled = true;
        }

        private void P3BgOverlay_Drop(object sender, DragEventArgs e)
        {
            var imgs = ExpandDroppedPaths(e.Data, ImageExts).ToList();
            if (imgs.Count > 0) AddBgPaths(true, imgs);
            e.Handled = true;
        }

        private readonly object _saveFileLock = new object();

        private void SaveSettings()
        {
            if (_isInitializing) return;
            _saveDebounceTimer?.Stop();
            _saveDebounceTimer?.Start();
        }

        private void SaveSettingsNow(bool asyncWrite)
        {
            if (_isInitializing) return;
            try
            {
                if (ColLeft.ActualWidth > 100) _settings.LeftColumnWidth = ColLeft.ActualWidth;
                if (_settings.ShowLightOrgan && !_floatingWindows.ContainsKey("Organ") && RowOrgan.ActualHeight > 50)
                    _settings.OrganHeight = RowOrgan.ActualHeight;
                if (!_mixerDetached && MixerHost.ActualHeight > 100)
                    _settings.MicListHeight = MixerHost.ActualHeight;
                if (!_floatingWindows.ContainsKey("Playlist") && PlaylistBoxWrap.ActualHeight > 60)
                    _settings.PlaylistHeight = PlaylistBoxWrap.ActualHeight;
                if (_settings.JingleListExpanded && P3ListBoxWrap.ActualHeight > 40)
                    _settings.JingleListHeight = P3ListBoxWrap.ActualHeight;

                _settings.PlaylistPaths = _allTracks.Select(t => t.FilePath).ToList();
                _settings.FavoritePaths = _allTracks.Where(t => t.IsFavorite).Select(t => t.FilePath).ToList();
                _settings.JinglePaths = _jingles.Select(j => j.FilePath).ToList();

                string json = JsonSerializer.Serialize(_settings);
                string tmp = Path.Combine(_appDataDir, "settings_native_v4.tmp");
                string dst = Path.Combine(_appDataDir, "settings_native_v4.json");
                void WriteDisk()
                {
                    lock (_saveFileLock)
                    {
                        try { File.WriteAllText(tmp, json); File.Move(tmp, dst, true); } catch { }
                    }
                }
                if (asyncWrite) Task.Run(WriteDisk);
                else WriteDisk();
            }
            catch { }
        }

        private void SetStatus(string msg) { if (TxtStatus != null) TxtStatus.Text = msg; }
    }
}
