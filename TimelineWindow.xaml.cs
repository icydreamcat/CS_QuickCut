using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace CS_QuickCut;

/// <summary>
/// 屏幕底部的横向时间轴条：时间轴、播放控制、相机模式、角色切换、录制路径。
/// 时间轴/关键帧数据仍由 MainWindow 持有，这里只做显示和命令转发。
/// </summary>
public partial class TimelineWindow : Window
{
    private readonly MainWindow _main;
    private readonly DispatcherTimer _pathTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly string _recordPath = Path.Combine(Path.GetTempPath(), "cutline_recorded_path.xml");
    private bool _barOpen = true;
    private int _gameUiMode;
    private bool _xrayOn;
    private double _displayTick;
    private double _targetTick;
    private readonly DispatcherTimer _smoothTickTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private bool _recordingPath;
    private bool _sampling;
    private bool _viewInit;
    private bool _keysViewInit;
    private int _samples;
    private int? _inTick;
    private int? _outTick;

    // dock geometry is defined by the design system, in DIP.
    // Full-screen bounds on purpose: the dock hugs the game's screen bottom,
    // it does not dodge the taskbar (windowed mode can be handled later).
    private const double BarHeight = 242;
    private const double HandleHeight = 40;

    public TimelineWindow(MainWindow main)
    {
        InitializeComponent();
        _main = main;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && _main.WindowState != WindowState.Minimized)
                _main.WindowState = WindowState.Minimized;
        };

        double sw = SystemParameters.PrimaryScreenWidth;
        double sh = SystemParameters.PrimaryScreenHeight;
        Width = sw;
        Height = BarHeight;
        Left = 0;
        Top = sh - BarHeight;
        _main.LocationChanged += (_, _) => { if (IsLoaded) PositionBelowMain(); };
        _main.SizeChanged += (_, _) => { if (IsLoaded) PositionBelowMain(); };
        Loaded += (_, _) =>
        {
            _barOpen = true;
            Height = BarHeight;
            DockCard.Visibility = Visibility.Visible;
            PositionBelowMain();
            UpdateHandleGlyph();
            Dispatcher.BeginInvoke(() =>
            {
                if (!_barOpen) _barOpen = true;
                PositionBelowMain();
                UpdateHandleGlyph();
            }, DispatcherPriority.ApplicationIdle);
        };

        Timeline.Rate = 64;
        Timeline.TotalTicks = 600000;
        Timeline.SetView(0, 60000);
        Timeline.ViewChanged += SyncTimelineScroll;
        Timeline.SeekRequested += tick => _main.RequestSeek(tick);
        Timeline.SetInRequested += tick => _main.SetSegmentIn(tick);
        Timeline.SetOutRequested += tick => _main.SetSegmentOut(tick);
        Timeline.ClearSegmentRequested += () => _main.ClearSegment();
        Timeline.KeySelected += key =>
        {
            if (key?.Tag is CameraKeyView camera)
                _main.SelectCameraKey(camera.Tick);
        };

        _main.SessionUpdated += OnSession;
        _main.KeysUpdated += OnKeys;
        _main.EventsUpdated += OnEvents;
        _pathTimer.Tick += OnPathTick;

        TotalBox.Text = "600000";
        TotalBox.TextChanged += (_, _) =>
        {
            if (double.TryParse(TotalBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double total) && total > 0)
                Timeline.TotalTicks = total;
        };

        SegmentStrip.ItemsSource = _main.Segments;
        _main.Segments.CollectionChanged += (_, _) => UpdateSegmentStripEmpty();
        UpdateSegmentStripEmpty();
        CurrentText.Text = "未连接";
        SyncTimelineScroll();
        _smoothTickTimer.Tick += SmoothTick;
        UpdateGameUiButtons();
        Timeline.TotalTicks = 600000;
        Timeline.SetView(0, 60000);
        Closed += (_, _) =>
        {
            _main.SessionUpdated -= OnSession;
            _main.KeysUpdated -= OnKeys;
            _main.EventsUpdated -= OnEvents;
            _pathTimer.Stop();
        };
    }

    private void TimelineHandle_Click(object sender, RoutedEventArgs e)
    {
        _barOpen = !_barOpen;
        UpdateHandleGlyph();
        double sh = SystemParameters.PrimaryScreenHeight;
        if (_barOpen)
        {
            Height = BarHeight;
            DockCard.Visibility = Visibility.Visible;
        }
        else
        {
            DockCard.Visibility = Visibility.Collapsed;
            Height = HandleHeight;
        }
        double target = sh - (_barOpen ? BarHeight : HandleHeight);
        MotionHelper.AnimateTo(this, Left, target, 220);
    }

    private void UpdateSegmentStripEmpty()
    {
        if (SegmentStripEmpty != null)
            SegmentStripEmpty.Visibility = _main.Segments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    private void PositionBelowMain()
    {
        try
        {
            IntPtr main = new WindowInteropHelper(_main).Handle;
            IntPtr self = new WindowInteropHelper(this).Handle;
            if (main == IntPtr.Zero || self == IntPtr.Zero) return;
            if (!GetWindowRect(main, out RECT r)) return;

            int screenW = GetSystemMetrics(0);
            int screenH = GetSystemMetrics(1);
            int height = 242;
            int y = r.Bottom + 8;
            if (y + height > screenH) y = Math.Max(0, screenH - height);

            // Use physical pixels so the 125%/150% DPI scaling cannot overlap the panel.
            SetWindowPos(self, new IntPtr(-1), 0, y, screenW, height, 0x0010);
        }
        catch { }
    }

    private void UpdateHandleGlyph()
    {
        if (TimelineChevron != null) TimelineChevron.Text = _barOpen ? "⌄" : "⌃";
    }

    private bool _syncingScroll;

    private void SyncTimelineScroll()
    {
        if (_syncingScroll) return;
        _syncingScroll = true;
        TimelineScroll.Maximum = Math.Max(1, Timeline.TotalTicks);
        TimelineScroll.ViewportSize = Math.Max(1, Timeline.ViewEnd - Timeline.ViewStart);
        TimelineScroll.Value = Math.Clamp(Timeline.ViewStart, 0, Math.Max(0, TimelineScroll.Maximum - TimelineScroll.ViewportSize));
        TimelineScroll.LargeChange = TimelineScroll.ViewportSize * 0.8;
        TimelineScroll.SmallChange = Math.Max(16, TimelineScroll.ViewportSize * 0.05);
        _syncingScroll = false;
    }

    private void TimelineScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingScroll) return;
        _syncingScroll = true;
        Timeline.SetView(e.NewValue, e.NewValue + TimelineScroll.ViewportSize);
        _syncingScroll = false;
    }

    private void SmoothTick(object? sender, EventArgs e)
    {
        double diff = _targetTick - _displayTick;
        if (Math.Abs(diff) < 0.6)
        {
            _displayTick = _targetTick;
            Timeline.CurrentTick = _displayTick;
            _smoothTickTimer.Stop();
            return;
        }
        _displayTick += diff * 0.22;
        Timeline.CurrentTick = _displayTick;
    }

    public void SetSegmentMarkers(int? inTick, int? outTick)
    {
        _inTick = inTick;
        _outTick = outTick;
        Timeline.SetSegment(inTick, outTick);
    }

    private void OnSession()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible) return;
            if (!_main.IsConnected)
            {
                SegmentStrip.ItemsSource = _main.Segments;
        _main.Segments.CollectionChanged += (_, _) => UpdateSegmentStripEmpty();
        UpdateSegmentStripEmpty();
        CurrentText.Text = "未连接";
        SyncTimelineScroll();
        _smoothTickTimer.Tick += SmoothTick;
        UpdateGameUiButtons();
        Timeline.TotalTicks = 600000;
        Timeline.SetView(0, 60000);
                return;
            }

            var state = _main.LastState;
            _targetTick = state.Tick;
            if (!_smoothTickTimer.IsEnabled) _smoothTickTimer.Start();
            CurrentText.Text = $"{_main.FormatTick(state.Tick)} · {state.Tick}/{Timeline.TotalTicks:0}";
            DockTimeText.Text = _main.FormatTick(state.Tick);
            DockRecText.Text = _main.IsRecording ? "REC" : "—";
            DockTickrateText.Text = $"{_main.LastState.TickRate:0} T/S";
            if (!_viewInit && state.Tick > 0)
            {
                _viewInit = true;
                Timeline.SetView(Math.Max(0, state.Tick - 3000), state.Tick + 6000);
            }

            double span = Timeline.ViewEnd - Timeline.ViewStart;
            if (span > 1)
            {
                if (state.Tick > Timeline.ViewEnd)
                    Timeline.SetView(state.Tick - span * 0.85, state.Tick + span * 0.15);
                else if (state.Tick < Timeline.ViewStart)
                    Timeline.SetView(Math.Max(0, state.Tick - span * 0.15), state.Tick + span * 0.85);
            }
        });
    }

    private void OnKeys() => Dispatcher.BeginInvoke(BuildKeys);

    private void OnEvents() => Dispatcher.BeginInvoke(() => Timeline.SetEvents(_main.Events));

    private void BuildKeys()
    {
        var map = new Dictionary<int, (bool cam, bool dof, object? tag)>();
        foreach (var key in _main.CameraKeys)
        {
            if (map.TryGetValue(key.Tick, out var old))
                map[key.Tick] = (true, old.dof, key);
            else
                map[key.Tick] = (true, false, key);
        }
        foreach (var key in _main.DofKeys)
        {
            if (map.TryGetValue(key.Tick, out var old))
                map[key.Tick] = (old.cam, true, old.tag ?? key);
            else
                map[key.Tick] = (false, true, key);
        }

        Timeline.SetKeys(map.Select(kv => new TimelineKey
        {
            Tick = kv.Key,
            Camera = kv.Value.cam,
            Dof = kv.Value.dof,
            Tag = kv.Value.tag,
        }));

        if (!_keysViewInit && map.Count > 0)
        {
            _keysViewInit = true;
            int min = map.Keys.Min();
            int max = map.Keys.Max();
            Timeline.SetView(Math.Max(0, min - 200), max + 600);
        }
    }

    private async void Role_Click(object sender, RoutedEventArgs e)
    {
        await _main.SendCommandAsync("mirv_campath enabled 0");
        await _main.SendCommandAsync("mirv_input end");
        await _main.SendCommandAsync("spec_mode 1");
        PathInfo.Text = "角色相机";
    }

    private async void Custom_Click(object sender, RoutedEventArgs e)
    {
        await _main.SendCommandAsync("mirv_campath enabled 0");
        await _main.SendCommandAsync("mirv_input camera");
        PathInfo.Text = "自定义相机";
    }

    private async void PrevPlayer_Click(object sender, RoutedEventArgs e) => await _main.SendCommandAsync("spec_prev");

    private async void NextPlayer_Click(object sender, RoutedEventArgs e) => await _main.SendCommandAsync("spec_next");

    private async void ApplyPlayer_Click(object sender, RoutedEventArgs e)
    {
        string name = PlayerBox.Text.Trim();
        if (name.Length == 0) return;
        await _main.SendCommandAsync($"spec_player \"{name}\"");
        await _main.SendCommandAsync("spec_mode 1");
        PathInfo.Text = "角色: " + name;
    }

    private async void FirstPerson_Click(object sender, RoutedEventArgs e) => await _main.SendCommandAsync("spec_mode 1");

    private async void GameUiMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!int.TryParse(tag, out int mode)) return;

        _gameUiMode = mode;
        _main.GameUiMode = mode;
        if (mode == 0)
        {
            await _main.SendCommandAsync("demo_ui_mode 0");
            await _main.SendCommandAsync("demoui 0");
        }
        else
        {
            await _main.SendCommandAsync("demoui 1");
            await _main.SendCommandAsync($"demo_ui_mode {mode}");
        }
        UpdateGameUiButtons();
    }

    private async void Xray_Click(object sender, RoutedEventArgs e)
    {
        _xrayOn = !_xrayOn;
        await _main.SendCommandAsync($"spec_show_xray {(_xrayOn ? 1 : 0)}");
        XrayBtnText.Text = _xrayOn ? "X光 开" : "X光";
        XrayBtn.Background = new SolidColorBrush(_xrayOn
            ? Color.FromRgb(0x2F, 0x6B, 0x5A)
            : Color.FromRgb(0xFF, 0xFF, 0xFF));
        XrayBtn.Foreground = _xrayOn ? Brushes.White : (Brush)FindResource("Ink");
        XrayBtnText.Foreground = XrayBtn.Foreground;
    }

    private void UpdateGameUiButtons()
    {
        var accent = new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0x5A));
        var normal = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        GameUiOffBtn.Background = _gameUiMode == 0 ? accent : normal;
        GameUiMinBtn.Background = _gameUiMode == 1 ? accent : normal;
        GameUiFullBtn.Background = _gameUiMode == 2 ? accent : normal;
        GameUiOffBtn.Foreground = _gameUiMode == 0 ? Brushes.White : (Brush)FindResource("Ink");
        GameUiMinBtn.Foreground = _gameUiMode == 1 ? Brushes.White : (Brush)FindResource("Ink");
        GameUiFullBtn.Foreground = _gameUiMode == 2 ? Brushes.White : (Brush)FindResource("Ink");
        GameUiOffText.Foreground = GameUiOffBtn.Foreground;
        GameUiMinText.Foreground = GameUiMinBtn.Foreground;
        GameUiFullText.Foreground = GameUiFullBtn.Foreground;
    }

    private async void RecordPath_Click(object sender, RoutedEventArgs e)
    {
        if (_recordingPath)
            await StopPathAsync();
        else
            await StartPathAsync();
    }

    private async Task StartPathAsync()
    {
        _recordingPath = true;
        _samples = 0;
        RecordPathBtn.Content = "■ 停止路径";
        PathInfo.Text = "路径采样中…";

        await _main.SendCommandAsync("mirv_campath enabled 0");
        await _main.SendCommandAsync("mirv_input camera");

        File.WriteAllText(_recordPath,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><campath><points></points></campath>");
        await _main.SendCommandAsync($"mirv_campath load \"{_recordPath}\"");

        if (_main.HasState && _main.LastState.Paused)
            await _main.SendCommandAsync("demo_resume");

        _pathTimer.Start();
    }

    private async void OnPathTick(object? sender, EventArgs e)
    {
        if (!_recordingPath || _sampling) return;
        _sampling = true;
        try
        {
            await _main.SendCommandAsync("mirv_campath add");
            _samples++;
            PathInfo.Text = $"采样 {_samples}";
        }
        finally
        {
            _sampling = false;
        }
    }

    private async Task StopPathAsync()
    {
        _pathTimer.Stop();
        _recordingPath = false;
        RecordPathBtn.Content = "● 录制路径";

        await _main.SendCommandAsync($"mirv_campath save \"{_recordPath}\"");
        await _main.RefreshCameraAsync();
        await _main.SendCommandAsync("mirv_campath enabled 1");
        PathInfo.Text = $"路径 {_samples} 帧";

        var keys = _main.CameraKeys;
        if (keys.Count > 0)
            Timeline.SetView(Math.Max(0, keys.Min(k => k.Tick) - 100), keys.Max(k => k.Tick) + 400);
    }

    private async void Smooth_Click(object sender, RoutedEventArgs e) => await _main.SmoothPathAsync();

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        bool paused = (PlayBtn.Content as string) == "播放";
        await _main.SendCommandAsync(paused ? "demo_resume" : "demo_pause");
        if (!paused) await _main.SendCommandAsync("demoui 0");
        PlayBtn.Content = paused ? "暂停" : "播放";
    }

    private async void SpeedGear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double speed)) return;

        _main.PlaybackSpeed = speed;
        foreach (var child in SpeedPanel.Children)
        {
            if (child is Button b)
            {
                b.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
                b.Foreground = (Brush)FindResource("Ink");
            }
        }
        btn.Background = new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0x5A));
        btn.Foreground = Brushes.White;

        await _main.SendCommandAsync($"demo_timescale {speed.ToString(CultureInfo.InvariantCulture)}");
    }

    private void Window_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        var p = e.GetPosition(Timeline);
        if (p.X < 0 || p.Y < 0 || p.X > Timeline.ActualWidth || p.Y > Timeline.ActualHeight) return;
        Timeline.Zoom(e.Delta > 0 ? 0.8 : 1.25);
        e.Handled = true;
    }

    private void Timeline_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        Timeline.Zoom(e.Delta > 0 ? 0.8 : 1.25);
        e.Handled = true;
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.ZoomOut();

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.ZoomIn();

    private void Fit_Click(object sender, RoutedEventArgs e) => Timeline.FitAll();

    private async void AddKey_Click(object sender, RoutedEventArgs e) => await _main.AddCameraKeyAsync();

    private async void DeleteKey_Click(object sender, RoutedEventArgs e) => await _main.DeleteSelectedCameraKeyAsync();
}
