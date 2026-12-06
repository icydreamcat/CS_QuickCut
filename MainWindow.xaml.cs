using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Win32;

namespace CS_QuickCut;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly HlvePipe _pipe;
    private readonly TickTime _tt = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ObservableCollection<CameraKeyView> _camKeys = new();
    private readonly List<TimelineEvent> _events = new();
    private readonly ObservableCollection<SegmentView> _segments = new();
    private int? _pendingIn;
    private SegmentView? _activeSegment;
    private double _scrollTarget;
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private double _bodyScrollTarget;
    private readonly DispatcherTimer _bodyScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly ObservableCollection<DofKeyView> _dofKeys = new();
    private readonly List<DofKey> _dofModel = new();

    private HotkeyManager? _hotkeys;
    private XDocument? _campath;
    private readonly string _campathPath;
    private HlveState _last;
    private bool _hasState;
    private bool _recording;
    private int _recStart;
    private int _recEnd;
    private bool _stopping;
    private bool _exporting;
    private bool _flying;
    private bool _closing;
    private TimelineWindow? _timelineWindow;
    private bool _panelOpen = true;
    private bool _rangeInitialized;
    private bool? _lastConnected;
    private readonly SemaphoreSlim _uiSettingsLock = new(1, 1);
    private int _uiSettingsVersion;

    private const double UnitsPerMeter = 39.37;

    public ObservableCollection<SegmentView> Segments => _segments;
    public bool IsRecording => _recording;

    public MainWindow()
    {
        _settings = SettingsStore.Load();
        _pipe = new HlvePipe(string.IsNullOrWhiteSpace(_settings.PipeName) ? "hlve" : _settings.PipeName);
        _campathPath = Path.Combine(Path.GetTempPath(), "cutline_campath.xml");

        InitializeComponent();

        foreach (var check in new[] { HudCheck, RadarCheck, DeathNoticeCheck, TeamIdCheck, CrosshairCheck, ViewModelCheck, DeathOnlyCheck })
        {
            check.Checked += UiCheck_Changed;
            check.Unchecked += UiCheck_Changed;
        }
        DeathOnlyCheck.Checked += HudMode_Changed;
        DeathOnlyCheck.Unchecked += HudMode_Changed;
        UpdateHudModeState();


        KeyList.ItemsSource = _camKeys;
        DofList.ItemsSource = _dofKeys;
        SegmentList.ItemsSource = _segments;
        _segments.CollectionChanged += (_, _) => { UpdateSegmentEmpty(); UpdateTableHeights(); };
        _camKeys.CollectionChanged += (_, _) => UpdateTableHeights();
        UpdateSegmentEmpty();
        UpdateTableHeights();

        Timeline.Rate = 64;
        Timeline.TotalTicks = 600000;
        Timeline.SetView(0, 60000);
        Timeline.SeekRequested += OnTimelineSeek;
        Timeline.KeySelected += OnTimelineKeySelected;
        TotalTickBox.Text = "600000";
        TotalTickBox.TextChanged += (_, _) => ApplyTimelineTotal();
        _seekTimer.Tick += OnSeekTimerTick;

        ApplySettingsToUi();
        UpdateHlaeUi();
        RestoreWindowPosition();
        MainScroll.ScrollChanged += MainScroll_ScrollChanged;
        MainScroll.ScrollToTop();
        Dispatcher.BeginInvoke(() => PanelBodyScroll?.ScrollToTop());

        _pipe.StateReceived += OnState;
        _pipe.LogReceived += OnGameLog;
        _pipe.ConnectionChanged += OnConnection;

        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;

        StartTickBox.TextChanged += (_, _) => UpdateExpected();
        EndTickBox.TextChanged += (_, _) => UpdateExpected();
        FpsBox.TextChanged += (_, _) => UpdateExpected();

        UpdateSliderLabels();
        UpdateExpected();
        UpdateRecordUi();

        TryLoadDof(OutputBox.Text);
    }

    // ---------------- lifecycle ----------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_timelineWindow == null)
        {
            _timelineWindow = new TimelineWindow(this);
            _timelineWindow.Closed += (_, _) => _timelineWindow = null;
            _timelineWindow.Show();
        }

        Log($"CS QuickCut 启动，管道 \\\\.\\pipe\\{_pipe.PipeName}");
        _ = _pipe.RunAsync(_cts.Token);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            _hotkeys = new HotkeyManager(this);
            _hotkeys.Pressed += id => Dispatcher.BeginInvoke(() => HandleHotkey(id));

            RegisterHotkey(1, 0x74, "F5 加关键帧");
            RegisterHotkey(2, 0x75, "F6 显隐");
            RegisterHotkey(3, 0x76, "F7 录制");
            RegisterHotkey(4, 0x77, "F8 暂停");
            RegisterHotkey(5, 0x78, "F9 飞行");
        }
        catch (Exception ex)
        {
            Log("热键初始化失败: " + ex.Message);
        }
    }

    private void RegisterHotkey(int id, uint vk, string name)
    {
        if (_hotkeys != null && !_hotkeys.Register(id, vk))
            Log($"热键 {name} 注册失败（可能被其他程序占用）");
    }

    private void HandleHotkey(int id)
    {
        switch (id)
        {
            case 1: _ = AddKeyAsync(); break;
            case 2: ToggleVisible(); break;
            case 3: _ = ToggleRecordAsync(); break;
            case 4: _ = PauseAsync(); break;
            case 5: _ = ToggleFlyAsync(); break;
        }
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        _closing = true;
        _cts.Cancel();
        _hotkeys?.Dispose();
        SaveSettings();
        await _pipe.DisposeAsync();
    }

    private void ToggleVisible()
    {
        if (Visibility == Visibility.Visible)
        {
            Hide();
        }
        else
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }
    }

    // ---------------- pipe ----------------

    private void OnConnection(bool connected)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            bool changed = _lastConnected != connected;
            _lastConnected = connected;

            StatusDot.Fill = new SolidColorBrush(connected ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0x64, 0x74, 0x8B));
            if (!_recording) StatusText.Text = connected ? "已连接" : "未连接";
            if (connected)
            {
                _ = RefreshCampathAsync();
            }
            if (!connected && _recording)
            {
                _recording = false;
                UpdateRecordUi();
            }

            if (changed) Log(connected ? "管道已连接" : "管道断开，1.5 秒后重连…");
            if (changed && connected) _ = RefreshCampathAsync();
        });
    }

    private void OnState(HlveState state)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            _last = state;
            _hasState = true;
            _tt.Update(state);

            TickText.Text = state.Tick.ToString(CultureInfo.InvariantCulture);
            TimeText.Text = TickTime.Format(_tt.ToTime(state.Tick));
            RateText.Text = $"{_tt.Rate:0} t";
            Timeline.CurrentTick = state.Tick;
            Timeline.Rate = _tt.Rate;
            TimelineInfo.Text = $"{TickTime.Format(_tt.ToTime(state.Tick))} · {state.Tick}/{Timeline.TotalTicks:0}";
            if (!_timelineInit && state.Tick > 0)
            {
                _timelineInit = true;
                Timeline.SetView(Math.Max(0, state.Tick - 3000), state.Tick + 6000);
            }
            TimeWarn.Visibility = _tt.Spread > 0.002 ? Visibility.Visible : Visibility.Collapsed;

            if (!_recording) StatusText.Text = state.Paused ? "已暂停" : "已连接";

            if (!_rangeInitialized && state.Tick > 0)
            {
                _rangeInitialized = true;
                StartTickBox.Text = state.Tick.ToString(CultureInfo.InvariantCulture);
                EndTickBox.Text = (state.Tick + (int)Math.Round(_tt.Rate * 10)).ToString(CultureInfo.InvariantCulture);
                UpdateExpected();
            }

            if (_recording)
            {
                int expected = ExpectedFrames();
                int frame = (int)Math.Round((state.Tick - _recStart) / Math.Max(1, _tt.Rate) * ParseFps() / Math.Max(0.01, PlaybackSpeed));
                FrameText.Text = $"frame {Math.Max(0, frame)} / {expected}";
                RecordInfo.Text = $"录制中 · {frame}/{expected} 帧";

                // addAtTick 成功时游戏会自己停；否则 tick 会继续走，这里兜底
                if (state.Tick >= _recEnd)
                {
                    _ = StopRecordingAsync();
                }
            }
            else
            {
                FrameText.Text = state.Paused ? "paused" : "frame —";
            }

            SessionUpdated?.Invoke();
        });
    }

    private void OnGameLog(string text)
    {
        if (text.StartsWith("[marker] ", StringComparison.Ordinal))
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _events.Add(new TimelineEvent { Tick = tick, Kind = parts[1] });
                    if (_events.Count > 20000) _events.RemoveRange(0, 5000);
                    EventsUpdated?.Invoke();
                });
            }
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_closing) Log(text);
        });
    }

    private async Task ExecAsync(string command)
    {
        if (!_pipe.Connected)
        {
            Log("未连接，跳过: " + command);
            return;
        }
        try
        {
            await _pipe.SendExecAsync(command, _cts.Token);
            Log("> " + command);
        }
        catch (Exception ex)
        {
            Log("发送失败: " + ex.Message);
        }
    }

    // ---------------- 定位 ----------------

    private async void Jump_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParsePosition(JumpBox.Text, out int tick))
        {
            Log("无法解析: " + JumpBox.Text);
            return;
        }
        await ExecAsync("demo_pause");
        await ExecAsync($"demo_gototick {tick}");
    }

    private async Task PauseAsync()
    {
        bool paused = _hasState && _last.Paused;
        await ExecAsync(paused ? "demo_resume" : "demo_pause");
    }

    private async void Pause_Click(object sender, RoutedEventArgs e) => await PauseAsync();

    private async Task ToggleFlyAsync()
    {
        _flying = !_flying;
        FlyBtn.Content = _flying ? "退出飞行" : "飞行";
        await ExecAsync(_flying ? "mirv_input camera" : "mirv_input end");
    }

    private async void Fly_Click(object sender, RoutedEventArgs e) => await ToggleFlyAsync();

    private bool TryParsePosition(string raw, out int tick)
    {
        tick = 0;
        raw = raw.Trim();
        if (raw.Length == 0) return false;

        if (raw.Contains(':'))
        {
            if (!TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out TimeSpan ts)) return false;
            tick = _tt.ToTick(ts.TotalSeconds);
            return tick >= 0;
        }

        if (raw.Contains('.'))
        {
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)) return false;
            tick = _tt.ToTick(seconds);
            return tick >= 0;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out tick) && tick >= 0;
    }

    // ---------------- UI 元素 ----------------

    private async void UiCheck_Changed(object sender, RoutedEventArgs e)
    {
        int version = ++_uiSettingsVersion;
        await Task.Delay(80);
        if (version != _uiSettingsVersion) return;
        await ApplyUiSettingsAsync();
    }

    private async Task ApplyUiSettingsAsync()
    {
        await _uiSettingsLock.WaitAsync();
        try
        {
            bool hud = HudCheck.IsChecked == true;
            bool radar = RadarCheck.IsChecked == true;
            bool death = DeathNoticeCheck.IsChecked == true;
            bool team = TeamIdCheck.IsChecked == true;
            bool cross = CrosshairCheck.IsChecked == true;
            bool deathOnly = DeathOnlyCheck.IsChecked == true;
            bool anyElement = hud || radar || death || team || cross || deathOnly;

            await ExecAsync("mirv_cvar_unhide_all");
            await ExecAsync("mirv_cvar_unlock_sv_cheats");
            await ExecAsync("sv_cheats 1");

            if (deathOnly)
            {
                // 仅击杀提示是全局 HUD 模式，优先于单元素开关；此时不再叠加 force 组合。
                await ExecAsync("cl_drawhud 1");
                await ExecAsync("cl_draw_only_deathnotices 1");
                await ExecAsync("cl_drawhud_force_radar -1");
                await ExecAsync("cl_drawhud_force_deathnotices 0");
                await ExecAsync("cl_drawhud_force_teamid_overhead -1");
                await ExecAsync("cl_crosshairalpha 0");
            }
            else
            {
                // 有任意 HUD 元素时保留正常 HUD 布局，再单独开关元素。
                // 不能在 cl_drawhud 0 下用 force_radar 1：CS2 会把它画成整屏大地图。
                await ExecAsync("cl_draw_only_deathnotices 0");
                await ExecAsync($"cl_drawhud {(anyElement ? 1 : 0)}");
                await ExecAsync($"cl_drawhud_force_radar {(radar ? 0 : -1)}");
                await ExecAsync($"cl_drawhud_force_deathnotices {(death ? 0 : -1)}");
                await ExecAsync($"cl_drawhud_force_teamid_overhead {(team ? 0 : -1)}");
                await ExecAsync($"cl_crosshairalpha {(cross ? 255 : 0)}");
            }
            await ExecAsync($"r_drawviewmodel {(ViewModelCheck.IsChecked == true ? 1 : 0)}");
            // 不改 demo_ui_mode / demoui：原版时间轴只由底部面板控制。
        }
        finally
        {
            _uiSettingsLock.Release();
        }
    }

    private void HudMode_Changed(object sender, RoutedEventArgs e) => UpdateHudModeState();

    private void UpdateHudModeState()
    {
        bool only = DeathOnlyCheck.IsChecked == true;
        HudCheck.IsEnabled = !only;
        RadarCheck.IsEnabled = !only;
        DeathNoticeCheck.IsEnabled = !only;
        TeamIdCheck.IsEnabled = !only;
        CrosshairCheck.IsEnabled = !only;
    }

    private static int ForceUi(bool show, bool hudOn) => !show ? -1 : (hudOn ? 0 : 1);

    private bool AnyPanoramaUi() =>
        HudCheck.IsChecked == true || RadarCheck.IsChecked == true ||
        DeathNoticeCheck.IsChecked == true || TeamIdCheck.IsChecked == true ||
        CrosshairCheck.IsChecked == true || DeathOnlyCheck.IsChecked == true;

    // 预览和录制必须走同一条捕获路径：有 HUD 就 afterUi，没有才 beforeUi。
    private string CaptureMode() => AnyPanoramaUi() ? "afterUi" : "beforeUi";

    private string UiModeText()
    {
        var parts = new List<string>();
        if (HudCheck.IsChecked == true) parts.Add("HUD");
        if (RadarCheck.IsChecked == true) parts.Add("雷达");
        if (DeathNoticeCheck.IsChecked == true) parts.Add("击杀");
        if (TeamIdCheck.IsChecked == true) parts.Add("队友ID");
        if (CrosshairCheck.IsChecked == true) parts.Add("准星");
        if (ViewModelCheck.IsChecked == true) parts.Add("手模");
        return parts.Count > 0 ? string.Join("+", parts) : "clean";
    }

    // ---------------- 预览 ----------------

    private PreviewWindow? _previewWindow;
    private EngineDofWindow? _engineDofWindow;
    private BitmapSource? _lastPreview;
    private readonly DispatcherTimer _seekTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private int _pendingSeekTick = -1;
    private bool _timelineInit;

    public event Action? SessionUpdated;
    public event Action? KeysUpdated;
    public event Action? EventsUpdated;

    public HlveState LastState => _last;
    public bool HasState => _hasState;
    public bool IsConnected => _pipe.Connected;
    public IReadOnlyList<CameraKeyView> CameraKeys => _camKeys;
    public IReadOnlyList<DofKeyView> DofKeys => _dofKeys;
    public IReadOnlyList<TimelineEvent> Events => _events;

    public Task SendCommandAsync(string command) => ExecAsync(command);
    public void RequestSeek(int tick) => OnTimelineSeek(tick);
    public Task RefreshCameraAsync() => RefreshCampathAsync();
    public Task AddCameraKeyAsync() => AddKeyAsync();
    public string FormatTick(int tick) => TickTime.Format(_tt.ToTime(tick));
    public double PlaybackSpeed { get; set; } = 1;
    public int GameUiMode { get; set; }

    public void SetSegmentIn(int tick)
    {
        _pendingIn = tick;
        StartTickBox.Text = tick.ToString(CultureInfo.InvariantCulture);
        EndTickBox.Text = "";
        UpdateExpected();
        _timelineWindow?.SetSegmentMarkers(tick, null);
        Log($"段落起始点：tick {tick}");
    }

    public void SetSegmentOut(int tick)
    {
        if (_pendingIn is not int start || tick <= start)
        {
            Log("先设起始点，且终点必须大于起点");
            return;
        }

        double rate = _tt.Rate > 0 ? _tt.Rate : 64;
        var segment = new SegmentView
        {
            Name = $"段落 {_segments.Count + 1}",
            Start = start,
            End = tick,
            Fps = ParseFps(),
            Rate = rate,
        };

        _segments.Add(segment);
        _pendingIn = null;
        SegmentList.SelectedItem = segment;
        SegmentList.ScrollIntoView(segment);
        StartTickBox.Text = start.ToString(CultureInfo.InvariantCulture);
        EndTickBox.Text = tick.ToString(CultureInfo.InvariantCulture);
        UpdateExpected();
        _timelineWindow?.SetSegmentMarkers(start, tick);
        Log($"已创建 {segment.Name}: {start} → {tick}");
    }

    public void ClearSegment()
    {
        if (_activeSegment != null)
        {
            _segments.Remove(_activeSegment);
            _activeSegment = null;
        }
        _pendingIn = null;
        StartTickBox.Text = "";
        EndTickBox.Text = "";
        UpdateExpected();
        _timelineWindow?.SetSegmentMarkers(null, null);
        Log("已清除段落");
    }

    private void ToolTab_Checked(object sender, RoutedEventArgs e)
    {
        if (ToolTabs == null) return;
        ToolTabs.SelectedIndex = CameraTabButton.IsChecked == true ? 0 : DofTabButton.IsChecked == true ? 1 : 2;
    }

    private void PanelBodyScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PanelBodyScroll == null) return;
        if (PanelBodyScroll.ScrollableHeight <= 0) return;
        e.Handled = true;
        if (!_bodyScrollTimer.IsEnabled)
            _bodyScrollTarget = PanelBodyScroll.VerticalOffset;
        _bodyScrollTarget = Math.Clamp(_bodyScrollTarget - e.Delta, 0, PanelBodyScroll.ScrollableHeight);
        if (!_bodyScrollTimer.IsEnabled)
        {
            _bodyScrollTimer.Tick += (_, _) =>
            {
                double current = PanelBodyScroll.VerticalOffset;
                double diff = _bodyScrollTarget - current;
                if (Math.Abs(diff) < 0.5)
                {
                    PanelBodyScroll.ScrollToVerticalOffset(_bodyScrollTarget);
                    _bodyScrollTimer.Stop();
                    return;
                }
                PanelBodyScroll.ScrollToVerticalOffset(current + diff * 0.22);
            };
            _bodyScrollTimer.Start();
        }
    }

    private void MainScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (MainScroll == null) return;

        if (!_scrollTimer.IsEnabled)
            _scrollTarget = MainScroll.VerticalOffset;

        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta * 0.9, 0, Math.Max(0, MainScroll.ScrollableHeight));

        if (!_scrollTimer.IsEnabled)
        {
            _scrollTimer.Tick += SmoothScrollTick;
            _scrollTimer.Start();
        }
    }

    private void SmoothScrollTick(object? sender, EventArgs e)
    {
        if (MainScroll == null) { _scrollTimer.Stop(); return; }
        double current = MainScroll.VerticalOffset;
        double diff = _scrollTarget - current;
        if (Math.Abs(diff) < 0.5)
        {
            MainScroll.ScrollToVerticalOffset(_scrollTarget);
            _scrollTimer.Stop();
            return;
        }
        MainScroll.ScrollToVerticalOffset(current + diff * 0.24);
    }

    private void UpdateTableHeights()
    {
        if (SegmentTableBorder == null || SegmentList == null) return;
        const double segmentBaseline = 170;
        const double cameraBaseline = 176;
        const int segmentCapacity = 5;
        const int cameraCapacity = 5;

        double segH = segmentBaseline + Math.Max(0, _segments.Count - segmentCapacity) * 28;
        SegmentTableBorder.Height = segH;
        SegmentList.Height = Math.Max(24, segH - 24);

        if (CameraTableBorder != null && KeyList != null)
        {
            double keyH = cameraBaseline + Math.Max(0, _camKeys.Count - cameraCapacity) * 28;
            CameraTableBorder.Height = keyH;
            KeyList.Height = Math.Max(24, keyH - 24);
        }
    }

    private void UpdateSegmentEmpty()
    {
        if (SegmentEmptyText != null)
            SegmentEmptyText.Visibility = _segments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SegmentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _activeSegment = SegmentList.SelectedItem as SegmentView;
        if (_activeSegment == null)
        {
            _timelineWindow?.SetSegmentMarkers(null, null);
            return;
        }

        StartTickBox.Text = _activeSegment.Start.ToString(CultureInfo.InvariantCulture);
        EndTickBox.Text = _activeSegment.End.ToString(CultureInfo.InvariantCulture);
        FpsBox.Text = _activeSegment.Fps.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateExpected();
        _timelineWindow?.SetSegmentMarkers(_activeSegment.Start, _activeSegment.End);
    }

    private async void ExportSegment_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSegment == null)
        {
            Log("先在右侧选中一个段落");
            return;
        }

        _activeSegment.Fps = ParseFps();
        StartTickBox.Text = _activeSegment.Start.ToString(CultureInfo.InvariantCulture);
        EndTickBox.Text = _activeSegment.End.ToString(CultureInfo.InvariantCulture);
        UpdateExpected();
        _timelineWindow?.SetSegmentMarkers(_activeSegment.Start, _activeSegment.End);
        await StartRecordingAsync();
    }

    private void DeleteSegment_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSegment == null)
        {
            Log("先在右侧选中一个段落");
            return;
        }

        int index = _segments.IndexOf(_activeSegment);
        _segments.Remove(_activeSegment);
        _activeSegment = null;
        StartTickBox.Text = "";
        EndTickBox.Text = "";
        UpdateExpected();
        _timelineWindow?.SetSegmentMarkers(null, null);

        if (_segments.Count > 0)
            SegmentList.SelectedIndex = Math.Min(index, _segments.Count - 1);

        Log("已删除段落，入点/出点已同步清除");
    }

    public void SelectCameraKey(int tick)
    {
        var key = _camKeys.FirstOrDefault(k => k.Tick == tick);
        if (key == null) return;
        KeyList.SelectedItem = key;
        KeyList.ScrollIntoView(key);
    }

    public async Task SmoothPathAsync()
    {
        if (_campath == null)
        {
            Log("没有 campath");
            return;
        }

        var nodes = CampathFile.Points(_campath)
            .Select(p => new
            {
                T = CampathFile.GetDouble(p, "t"),
                X = CampathFile.GetDouble(p, "x"),
                Y = CampathFile.GetDouble(p, "y"),
                Z = CampathFile.GetDouble(p, "z"),
                Rx = CampathFile.GetDouble(p, "rx"),
                Ry = CampathFile.GetDouble(p, "ry"),
                Rz = CampathFile.GetDouble(p, "rz"),
                Fov = CampathFile.GetDouble(p, "fov"),
            })
            .OrderBy(n => n.T)
            .ToList();

        if (nodes.Count < 2)
        {
            Log("至少需要 2 个关键帧才能平滑");
            return;
        }

        double total = nodes[^1].T - nodes[0].T;
        double step = Math.Max(2.0 / Math.Max(1, _tt.Rate), total / 5000.0);
        var points = new XElement("points");

        for (int i = 0; i < nodes.Count - 1; i++)
        {
            var a = nodes[i];
            var b = nodes[i + 1];
            double span = b.T - a.T;
            if (span <= 1e-6) continue;

            for (double t = a.T; t < b.T - 1e-6; t += step)
            {
                double u = (t - a.T) / span;
                double e = u * u * (3 - 2 * u); // smoothstep：起点/终点速度为 0

                points.Add(new XElement("p",
                    new XAttribute("t", t.ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("x", Lerp(a.X, b.X, e).ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("y", Lerp(a.Y, b.Y, e).ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("z", Lerp(a.Z, b.Z, e).ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("rx", LerpAngle(a.Rx, b.Rx, e).ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("ry", LerpAngle(a.Ry, b.Ry, e).ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("rz", LerpAngle(a.Rz, b.Rz, e).ToString("0.######", CultureInfo.InvariantCulture)),
                    new XAttribute("fov", Lerp(a.Fov, b.Fov, e).ToString("0.######", CultureInfo.InvariantCulture))));
            }
        }

        var last = nodes[^1];
        points.Add(new XElement("p",
            new XAttribute("t", last.T.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("x", last.X.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("y", last.Y.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("z", last.Z.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("rx", last.Rx.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("ry", last.Ry.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("rz", last.Rz.ToString("0.######", CultureInfo.InvariantCulture)),
            new XAttribute("fov", last.Fov.ToString("0.######", CultureInfo.InvariantCulture))));

        string smoothPath = Path.Combine(Path.GetTempPath(), "cutline_smooth_path.xml");
        new XDocument(new XElement("campath", points)).Save(smoothPath);

        await ExecAsync($"mirv_campath load \"{smoothPath}\"");
        await ExecAsync("mirv_campath offset 0");
        await ExecAsync("mirv_campath enabled 1");
        Log($"已平滑路径：{nodes.Count} 个原始帧 → {points.Elements().Count()} 个采样帧");
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double LerpAngle(double a, double b, double t)
    {
        double d = b - a;
        while (d > 180) d -= 360;
        while (d < -180) d += 360;
        return a + d * t;
    }

    public async Task DeleteSelectedCameraKeyAsync()
    {
        if (_campath == null || KeyList.SelectedItem is not CameraKeyView key || key.Element == null)
        {
            Log("先选一个关键帧");
            return;
        }

        key.Element.Remove();
        CampathFile.Save(_campath, _campathPath);
        await ExecAsync($"mirv_campath load \"{_campathPath}\"");
        await ExecAsync("mirv_campath offset 0");
        if (_camKeys.Count - 1 >= 4) await ExecAsync("mirv_campath enabled 1");
        RebuildCamKeys();
        Log("已删除选中关键帧");
    }

    private async void Preview_Click(object sender, RoutedEventArgs e) => await PreviewFrameAsync();

    private void EngineDof_Click(object sender, RoutedEventArgs e)
    {
        if (_engineDofWindow == null)
        {
            _engineDofWindow = new EngineDofWindow(ExecAsync);
            _engineDofWindow.Closed += (_, _) => _engineDofWindow = null;
        }
        _engineDofWindow.Show();
        _engineDofWindow.Activate();
    }

    private void PreviewWindow_Click(object sender, RoutedEventArgs e)
    {
        EnsurePreviewWindow();
        if (_previewWindow == null) return;
        _previewWindow.Show();
        _previewWindow.Activate();
        if (_lastPreview != null)
            _previewWindow.SetFrame(_lastPreview, PreviewInfo.Text);
    }

    private void EnsurePreviewWindow()
    {
        if (_previewWindow != null) return;
        _previewWindow = new PreviewWindow();
        _previewWindow.Closed += (_, _) => _previewWindow = null;
    }

    private async Task PreviewFrameAsync()
    {
        if (!_pipe.Connected)
        {
            Log("未连接，无法预览");
            return;
        }

        PreviewBtn.IsEnabled = false;
        try
        {
            // 预览只读当前画面，不改 demo 暂停/时间轴；时间轴只由底部面板控制。
            string dir = Path.Combine(Path.GetTempPath(), "cutlinePreview");
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);

            await ExecAsync("mirv_streams record startMovieWav 0");
            await ExecAsync("mirv_streams record fps 60");
            await ExecAsync($"mirv_streams record name \"{dir}\"");
            await ExecAsync("mirv_streams record screen enabled 0");
            await ExecAsync("mirv_streams remove cutlinePreview");
            await ExecAsync("mirv_streams add normal cutlinePreview");

            await ApplyUiSettingsAsync();
            // 预览不改 demo_ui_mode / demoui；HUD 选项只改游戏 HUD 本身。
            // beforeUi 本身就不含 HUD，干净画面由捕获点保证。
            await Task.Delay(200);
            string capture = CaptureMode();
            await ExecAsync($"mirv_streams edit cutlinePreview capture {capture}");
            await ExecAsync("mirv_streams edit cutlinePreview settings afxClassic");

            await ExecAsync("mirv_streams record start");

            /* HLAE stream 只取第一张 TGA，不在预览时录一长串帧 */
            string? tga = null;
            for (int i = 0; i < 60 && tga == null; i++)
            {
                await Task.Delay(20);
                if (!Directory.Exists(dir)) continue;
                tga = Directory.GetFiles(dir, "*.tga", SearchOption.AllDirectories)
                    .OrderBy(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }

            await ExecAsync("mirv_streams record end");
            await ExecAsync("mirv_streams remove cutlinePreview");
            await ExecAsync("mirv_streams record startMovieWav 1");

            if (tga == null)
            {
                Log("预览失败：没有生成帧");
                return;
            }

            var bitmap = TgaDecoder.Load(tga);
            _lastPreview = bitmap;
            PreviewImage.Source = bitmap;

            string info = $"tick {(_hasState ? _last.Tick : 0)} · {bitmap.PixelWidth}×{bitmap.PixelHeight} · {UiModeText()}";
            PreviewInfo.Text = info;
            EnsurePreviewWindow();
            _previewWindow?.SetFrame(bitmap, info);
            Log("预览帧: " + Path.GetFileName(tga));
        }
        catch (Exception ex)
        {
            Log("预览失败: " + ex.Message);
        }
        finally
        {
            PreviewBtn.IsEnabled = true;
        }
    }

    // ---------------- 时间轴 ----------------

    private void OnTimelineSeek(int tick)
    {
        _pendingSeekTick = tick;
        _seekTimer.Stop();
        _seekTimer.Start();
    }

    private async void OnSeekTimerTick(object? sender, EventArgs e)
    {
        _seekTimer.Stop();
        int tick = _pendingSeekTick;
        _pendingSeekTick = -1;
        if (tick < 0 || !_pipe.Connected) return;

        if (_hasState && !_last.Paused)
            await ExecAsync("demo_pause");
        PlayPauseBtn.Content = "播放";
        await ExecAsync($"demo_gototick {tick}");
        await ExecAsync("demoui 0");
    }

    private void OnTimelineKeySelected(TimelineKey? key)
    {
        if (key?.Tag is CameraKeyView camera)
        {
            KeyList.SelectedItem = camera;
            KeyList.ScrollIntoView(camera);
        }
        else if (key?.Tag is DofKeyView dof)
        {
            DofList.SelectedItem = dof;
            DofList.ScrollIntoView(dof);
        }
    }

    private void ApplyTimelineTotal()
    {
        if (!double.TryParse(TotalTickBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double total) || total < 1)
            return;
        Timeline.TotalTicks = total;
        if (!_timelineInit)
        {
            _timelineInit = true;
            Timeline.SetView(0, Math.Min(total, 60000));
        }
    }

    private void FitTimeline_Click(object sender, RoutedEventArgs e) => Timeline.FitAll();

    private async void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        bool paused = (PlayPauseBtn.Content as string) == "播放";
        await ExecAsync(paused ? "demo_resume" : "demo_pause");
        PlayPauseBtn.Content = paused ? "暂停" : "播放";
    }

    private async void Speed025_Click(object sender, RoutedEventArgs e) => await ExecAsync("demo_timescale 0.25");

    private async void Speed1_Click(object sender, RoutedEventArgs e) => await ExecAsync("demo_timescale 1");

    private static bool TryDouble(System.Windows.Controls.TextBox box, out double value) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    // ---------------- 相机 ----------------

    private async void AddKey_Click(object sender, RoutedEventArgs e) => await AddKeyAsync();

    private async Task AddKeyAsync()
    {
        await ExecAsync("mirv_campath add");
        await Task.Delay(120);
        await RefreshCampathAsync();
    }

    private async void RefreshKeys_Click(object sender, RoutedEventArgs e) => await RefreshCampathAsync();

    private async Task RefreshCampathAsync()
    {
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "keyframe-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} refresh connected={_pipe.Connected}\n"); } catch { }
        if (!_pipe.Connected)
        {
            Log("未连接，无法读取 campath");
            return;
        }

        try
        {
            await ExecAsync("mirv_campath offset 0");
            if (File.Exists(_campathPath)) File.Delete(_campathPath);
            await ExecAsync($"mirv_campath save \"{_campathPath}\"");

            XDocument? doc = null;
            for (int i = 0; i < 25; i++)
            {
                await Task.Delay(60);
                doc = CampathFile.TryLoad(_campathPath);
                if (doc != null) break;
            }

            if (doc == null)
            {
                Log("读取 campath XML 失败");
                return;
            }

            _campath = doc;
            RebuildCamKeys();
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "keyframe-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} keys={_camKeys.Count}\n"); } catch { }
            Log($"已读取 {_camKeys.Count} 个关键帧");
        }
        catch (Exception ex)
        {
            Log("刷新失败: " + ex.Message);
        }
    }

    private void RebuildCamKeys()
    {
        _camKeys.Clear();
        var points = CampathFile.Points(_campath);
        int index = 1;
        foreach (var point in points)
        {
            double t = CampathFile.GetDouble(point, "t");
            int tick = _tt.GameTimeToTick(t);
            _camKeys.Add(new CameraKeyView
            {
                Index = index++,
                Tick = tick,
                Time = TickTime.Format(_tt.ToTime(tick)),
                Fov = CampathFile.GetDouble(point, "fov").ToString("0.#", CultureInfo.InvariantCulture),
                X = CampathFile.GetDouble(point, "x"),
                Y = CampathFile.GetDouble(point, "y"),
                Z = CampathFile.GetDouble(point, "z"),
                Pitch = CampathFile.GetDouble(point, "ry"),
                Yaw = CampathFile.GetDouble(point, "rz"),
                Roll = CampathFile.GetDouble(point, "rx"),
                Element = point,
            });
        }
        UpdateTimelineKeys();
    }

    private void UpdateTimelineKeys()
    {
        var map = new Dictionary<int, (bool cam, bool dof, object? tag)>();
        foreach (var key in _camKeys)
        {
            if (map.TryGetValue(key.Tick, out var old))
                map[key.Tick] = (true, old.dof, key);
            else
                map[key.Tick] = (true, false, key);
        }
        foreach (var key in _dofKeys)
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
        KeysUpdated?.Invoke();
    }

    private void KeyList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (KeyList.SelectedItem is CameraKeyView key)
        {
            KeyTickBox.Text = key.Tick.ToString(CultureInfo.InvariantCulture);
            KeyFovBox.Text = key.Fov;
            KeyXBox.Text = key.X.ToString("0.###", CultureInfo.InvariantCulture);
            KeyYBox.Text = key.Y.ToString("0.###", CultureInfo.InvariantCulture);
            KeyZBox.Text = key.Z.ToString("0.###", CultureInfo.InvariantCulture);
            KeyPitchBox.Text = key.Pitch.ToString("0.###", CultureInfo.InvariantCulture);
            KeyYawBox.Text = key.Yaw.ToString("0.###", CultureInfo.InvariantCulture);
            KeyRollBox.Text = key.Roll.ToString("0.###", CultureInfo.InvariantCulture);
            Timeline.CurrentTick = key.Tick;
            RequestSeek(key.Tick);
        }
    }

    private async void DeleteKey_Click(object sender, RoutedEventArgs e) => await DeleteSelectedCameraKeyAsync();

    private async void ApplyKeyEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_campath == null || KeyList.SelectedItem is not CameraKeyView key || key.Element == null)
        {
            Log("先选一个关键帧");
            return;
        }
        if (!int.TryParse(KeyTickBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick) || tick < 0)
        {
            Log("tick 无效");
            return;
        }
        if (!double.TryParse(KeyFovBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fov))
        {
            Log("fov 无效");
            return;
        }

        if (!TryDouble(KeyXBox, out double x) || !TryDouble(KeyYBox, out double y) ||
            !TryDouble(KeyZBox, out double z) || !TryDouble(KeyPitchBox, out double pitch) ||
            !TryDouble(KeyYawBox, out double yaw) || !TryDouble(KeyRollBox, out double roll))
        {
            Log("坐标/角度无效");
            return;
        }

        CampathFile.SetDouble(key.Element, "t", _tt.ToGameTime(tick));
        CampathFile.SetDouble(key.Element, "fov", fov);
        CampathFile.SetDouble(key.Element, "x", x);
        CampathFile.SetDouble(key.Element, "y", y);
        CampathFile.SetDouble(key.Element, "z", z);
        CampathFile.SetDouble(key.Element, "rx", roll);
        CampathFile.SetDouble(key.Element, "ry", pitch);
        CampathFile.SetDouble(key.Element, "rz", yaw);
        CampathFile.Save(_campath, _campathPath);

        await ExecAsync($"mirv_campath load \"{_campathPath}\"");
        await ExecAsync("mirv_campath offset 0");
        await ExecAsync("mirv_campath enabled 1");
        RebuildCamKeys();
        RequestSeek(tick);
        Log("已更新选中关键帧");
    }

    private async void EnableCampath_Click(object sender, RoutedEventArgs e)
    {
        if (_campath == null) await RefreshCampathAsync();
        if (_campath == null) return;

        if (!CampathFile.PadToFour(_campath, _tt.Rate))
        {
            Log("没有关键帧，无法启用");
            return;
        }

        CampathFile.Save(_campath, _campathPath);
        await ExecAsync($"mirv_campath load \"{_campathPath}\"");
        await ExecAsync("mirv_campath offset 0");
        await ExecAsync("mirv_campath enabled 1");
        await Task.Delay(80);
        RebuildCamKeys();
        Log("campath 已启用" + (CampathFile.Points(_campath).Count < 4 ? "" : ""));
    }

    private async void DisableCampath_Click(object sender, RoutedEventArgs e)
    {
        await ExecAsync("mirv_campath enabled 0");
        Log("campath 已停用");
    }

    // ---------------- 录制 ----------------

    private void StartNow_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasState) return;
        StartTickBox.Text = _last.Tick.ToString(CultureInfo.InvariantCulture);
    }

    private void EndNow_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasState) return;
        EndTickBox.Text = _last.Tick.ToString(CultureInfo.InvariantCulture);
    }

    private async void Record_Click(object sender, RoutedEventArgs e) => await ToggleRecordAsync();

    private async Task ToggleRecordAsync()
    {
        if (_recording) await StopRecordingAsync();
        else await StartRecordingAsync();
    }

    private async Task StartRecordingAsync()
    {
        if (!_pipe.Connected)
        {
            Log("未连接，无法录制");
            return;
        }
        if (!int.TryParse(StartTickBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
            !int.TryParse(EndTickBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) ||
            end <= start)
        {
            Log("录制区间无效");
            return;
        }

        double fps = ParseFps();
        string dir = OutputBox.Text.Trim();
        if (dir.Length == 0)
        {
            Log("先选输出目录");
            return;
        }

        try { Directory.CreateDirectory(dir); }
        catch (Exception ex) { Log("无法创建输出目录: " + ex.Message); return; }

        if (_campath == null) await RefreshCampathAsync();
        if (_campath == null || CampathFile.Points(_campath).Count < 4)
        {
            Log("关键帧不足 4 个，先在相机面板加帧并启用 campath");
            return;
        }

        SaveDofFile(dir);

        _recStart = start;
        _recEnd = end;

        await ExecAsync("demo_pause");
        await ExecAsync($"demo_gototick {Math.Max(0, start - 2)}");
        await Task.Delay(250);
        await ExecAsync($"mirv_campath load \"{_campathPath}\"");
        await ExecAsync("mirv_campath offset 0");
        await ExecAsync("mirv_campath enabled 1");
        await ExecAsync("mirv_fix time mode user");
        double fixedRate = fps / Math.Max(0.01, PlaybackSpeed);
        await ExecAsync($"mirv_fix time framerate {fixedRate.ToString("0.##", CultureInfo.InvariantCulture)}");
        await ExecAsync($"mirv_streams record fps {fps.ToString("0.##", CultureInfo.InvariantCulture)}");
        await ExecAsync($"mirv_streams record name \"{dir}\"");

        await ExecAsync("mirv_streams record screen enabled 0");

        string preset = PresetBox.Text.Trim();
        string streamSettings = (preset.Length > 0 && !preset.Equals("afxDefault", StringComparison.OrdinalIgnoreCase))
            ? preset
            : "afxClassic";

        await ExecAsync("mirv_streams remove cutline");
        await ExecAsync("mirv_streams add normal cutline");
        await ExecAsync($"mirv_streams edit cutline capture {CaptureMode()}");
        await ExecAsync($"mirv_streams edit cutline settings {streamSettings}");
        await ApplyUiSettingsAsync();
        await Task.Delay(200);
        await ExecAsync("mirv_streams record start");
        await ExecAsync("mirv_cmd clear");
        await ExecAsync("mirv_cmd enabled 1");
        await ExecAsync($"mirv_cmd addAtTick {end} \"mirv_streams record end\"");
        await ExecAsync($"mirv_cmd addAtTick {end} \"demo_pause\"");
        await ExecAsync("demo_resume");

        _recording = true;
        UpdateRecordUi();
        Log($"开始录制: {start} → {end} tick, {fps:0.##}fps × {PlaybackSpeed:0.##}, 输出 {dir}（含 2 帧预热，按 N 裁）");
    }

    private async Task StopRecordingAsync()
    {
        if (_stopping) return;
        _stopping = true;
        try
        {
            await ExecAsync("mirv_streams record end");
            await ExecAsync("mirv_streams remove cutline");
            await ExecAsync("demo_pause");
            await ExecAsync("mirv_cmd clear");
            _recording = false;
            UpdateRecordUi();
            Log("录制已停止");

            if (!_exporting)
            {
                _exporting = true;
                try
                {
                    string outputRoot = OutputBox.Text.Trim().Trim('"');
                    var result = await VideoExporter.ExportLatestAsync(
                        outputRoot, ParseFps(), new Progress<string>(Log));
                    Log(result.Message);
                }
                finally
                {
                    _exporting = false;
                }
            }
        }
        finally
        {
            try
            {
                await ExecAsync($"demo_ui_mode {GameUiMode}");
                if (GameUiMode == 0)
                {
                    await ExecAsync("demoui 0");
                }
                else
                {
                    await ExecAsync("demoui 0");
                    await ExecAsync("demoui");
                }
            }
            catch { }
            _stopping = false;
        }
    }

    private void UpdateRecordUi()
    {
        RecordBtnText.Text = _recording ? "停止录制" : "开始录制";
        RecordInfo.Text = _recording
            ? $"录制中 · {_recStart} → {_recEnd} tick · 期望 {ExpectedFrames()} 帧（+2 预热）"
            : "未录制";
        StatusText.Text = _recording ? "录制中" : (_hasState && _last.Paused ? "已暂停" : "已连接");
        RecordBtn.Background = (Brush)FindResource("Accent");
        RecordBtn.BorderBrush = RecordBtn.Background;
        RecordBtn.Foreground = (Brush)FindResource("Ink");
        RecordBtnText.Foreground = (Brush)FindResource("Ink");
    }

    private int ExpectedFrames()
    {
        if (!int.TryParse(StartTickBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
            !int.TryParse(EndTickBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) ||
            end <= start)
            return 0;
        return (int)Math.Round((end - start) / Math.Max(1, _tt.Rate) * ParseFps() / Math.Max(0.01, PlaybackSpeed));
    }

    private void UpdateExpected()
    {
        int frames = ExpectedFrames();
        ExpectedText.Text = frames > 0 ? $"≈ {frames} 帧" : "";
    }

    private double ParseFps()
    {
        return double.TryParse(FpsBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fps) && fps > 0
            ? fps
            : 60;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择录制输出目录" };
        if (Directory.Exists(OutputBox.Text)) dialog.InitialDirectory = OutputBox.Text;
        if (dialog.ShowDialog(this) == true)
        {
            OutputBox.Text = dialog.FolderName;
            TryLoadDof(OutputBox.Text);
        }
    }

    // ---------------- 景深 ----------------

    private void Focus_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();
    private void FStop_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();
    private void Focal_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();
    private void Coc_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void UpdateSliderLabels()
    {
        if (FocusVal == null || FStopVal == null || FocalVal == null || CocVal == null) return;
        FocusVal.Text = FocusSlider.Value.ToString("0.0", CultureInfo.InvariantCulture) + " m";
        FStopVal.Text = "f/" + FStopSlider.Value.ToString("0.0", CultureInfo.InvariantCulture);
        FocalVal.Text = FocalSlider.Value.ToString("0", CultureInfo.InvariantCulture) + " mm";
        CocVal.Text = CocSlider.Value.ToString("0.0", CultureInfo.InvariantCulture) + "×";
    }

    private void AddDofKey_Click(object sender, RoutedEventArgs e)
    {
        int tick = _hasState ? _last.Tick : 0;
        _dofModel.Add(new DofKey
        {
            Tick = tick,
            T = _tt.ToTime(tick),
            Focus = FocusSlider.Value,
            FStop = FStopSlider.Value,
            Focal = FocalSlider.Value,
            CocGain = CocSlider.Value,
        });
        RebuildDofViews();
        SaveDofFile(OutputBox.Text);
    }

    private void DeleteDofKey_Click(object sender, RoutedEventArgs e)
    {
        if (DofList.SelectedItem is not DofKeyView view)
        {
            Log("先选一个 DOF 关键帧");
            return;
        }
        if (view.Index >= 0 && view.Index < _dofModel.Count)
            _dofModel.RemoveAt(view.Index);
        RebuildDofViews();
        SaveDofFile(OutputBox.Text);
    }

    private void SaveDof_Click(object sender, RoutedEventArgs e) => SaveDofFile(OutputBox.Text);

    private void RebuildDofViews()
    {
        _dofModel.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        _dofKeys.Clear();
        for (int i = 0; i < _dofModel.Count; i++)
        {
            var key = _dofModel[i];
            _dofKeys.Add(new DofKeyView
            {
                Index = i,
                Tick = key.Tick,
                Time = TickTime.Format(_tt.ToTime(key.Tick)),
                Focus = key.Focus,
                FStop = key.FStop,
                Focal = key.Focal,
                CocGain = key.CocGain,
            });
        }
        UpdateTimelineKeys();
    }

    private void SaveDofFile(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            Directory.CreateDirectory(dir);
            var shot = new ShotDof
            {
                Fps = ParseFps(),
                UnitsPerMeter = UnitsPerMeter,
                Keys = _dofModel.OrderBy(k => k.Tick).ToList(),
            };
            string path = Path.Combine(dir, "shot.dof.json");
            File.WriteAllText(path, JsonSerializer.Serialize(shot, new JsonSerializerOptions { WriteIndented = true }));
            Log("已保存 " + path);
        }
        catch (Exception ex)
        {
            Log("保存 DOF 失败: " + ex.Message);
        }
    }

    private void TryLoadDof(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        string path = Path.Combine(dir, "shot.dof.json");
        if (!File.Exists(path)) return;

        try
        {
            var shot = JsonSerializer.Deserialize<ShotDof>(File.ReadAllText(path));
            if (shot?.Keys == null) return;
            _dofModel.Clear();
            _dofModel.AddRange(shot.Keys);
            RebuildDofViews();
            Log($"已载入 {_dofModel.Count} 个 DOF 关键帧");
        }
        catch
        {
            // 旧文件格式不兼容时忽略
        }
    }

    // ---------------- 设置 / 窗口 ----------------

    private void ApplySettingsToUi()
    {
        string output = string.IsNullOrWhiteSpace(_settings.OutputDir) ? DefaultOutputDir() : _settings.OutputDir;
        try { Directory.CreateDirectory(output); }
        catch { output = DefaultOutputDir(); }
        OutputBox.Text = output;
        PresetBox.Text = _settings.StreamPreset;
        FpsBox.Text = _settings.Fps.ToString("0.##", CultureInfo.InvariantCulture);
        FocusSlider.Value = _settings.Focus;
        FStopSlider.Value = _settings.FStop;
        FocalSlider.Value = _settings.Focal;
        CocSlider.Value = _settings.CocGain;
        Topmost = _settings.Topmost;
    }

    private void RestoreWindowPosition()
    {
        Height = 876;
        _panelOpen = true;
        Left = SystemParameters.PrimaryScreenWidth - Width - 24;
        Top = 24;
    }

    private const double HandleWidth = 30;

    private void PanelHandle_Click(object sender, RoutedEventArgs e)
    {
        _panelOpen = !_panelOpen;
        if (PanelTabText != null) PanelTabText.Text = _panelOpen ? "›" : "‹";
        double target = _panelOpen
            ? SystemParameters.PrimaryScreenWidth - 24 - Width
            : SystemParameters.PrimaryScreenWidth - HandleWidth;
        MotionHelper.AnimateTo(this, target, Top, 300);
    }

    // ---- overlay scrollbar: the scrollviewer keeps full card width ----
    private bool _syncingPanelScroll;

    private void PanelScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingPanelScroll || MainScroll == null) return;
        _syncingPanelScroll = true;
        MainScroll.ScrollToVerticalOffset(e.NewValue);
        _syncingPanelScroll = false;
    }

    private void MainScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_syncingPanelScroll || PanelScroll == null) return;
        _syncingPanelScroll = true;
        PanelScroll.Maximum = Math.Max(0, MainScroll.ScrollableHeight);
        PanelScroll.ViewportSize = Math.Max(1, MainScroll.ViewportHeight);
        PanelScroll.LargeChange = Math.Max(40, MainScroll.ViewportHeight * 0.8);
        PanelScroll.SmallChange = 48;
        PanelScroll.Value = MainScroll.VerticalOffset;
        PanelScroll.Opacity = MainScroll.ScrollableHeight > 4 ? 0.9 : 0;
        _syncingPanelScroll = false;
    }

    private void SaveSettings()
    {
        _settings.OutputDir = OutputBox.Text.Trim();
        _settings.StreamPreset = PresetBox.Text.Trim();
        _settings.Fps = ParseFps();
        _settings.Focus = FocusSlider.Value;
        _settings.FStop = FStopSlider.Value;
        _settings.Focal = FocalSlider.Value;
        _settings.CocGain = CocSlider.Value;
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Topmost = Topmost;
        SettingsStore.Save(_settings);
    }

    private static string DefaultOutputDir()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] candidates =
        {
            string.IsNullOrWhiteSpace(local) ? "" : Path.Combine(local, "CS_QuickCut", "Recordings"),
            Path.Combine(AppContext.BaseDirectory, "Recordings"),
            Path.Combine(Path.GetTempPath(), "CS_QuickCut", "Recordings")
        };
        foreach (string candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try { Directory.CreateDirectory(candidate); return candidate; }
            catch { }
        }
        return Path.GetTempPath();
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { }
        }
    }

    private async void ConfigureHlae_Click(object sender, RoutedEventArgs e)
    {
        await EnsureHlaeAsync(forcePrompt: true);
    }

    private async Task<bool> EnsureHlaeAsync(bool forcePrompt)
    {
        string dir = HlaeLauncher.ResolveDir(_settings.HlaeDir);
        if (HlaeLauncher.IsInstalled(dir))
        {
            _settings.HlaeDir = dir;
            SettingsStore.Save(_settings);
            UpdateHlaeUi();
            if (forcePrompt)
                MessageBox.Show("HLAE 已配置：\n" + dir, "HLAE 配置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        var answer = MessageBox.Show(
            "本机还没有配置 HLAE。\n\n" +
            "是否从 GitHub 下载 CS_QuickCut 使用的 HLAE " + HlaeInstaller.Version + "？\n" +
            "下载后会自动配置到：\n" + HlaeLauncher.DefaultDir,
            "HLAE 配置", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return false;

        HlaeConfigBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(Log);
            await HlaeInstaller.DownloadAndInstallAsync(HlaeLauncher.DefaultDir, progress);
            _settings.HlaeDir = HlaeLauncher.DefaultDir;
            SettingsStore.Save(_settings);
            UpdateHlaeUi();
            MessageBox.Show("HLAE 配置完成。\n现在可以点击“启动 CS2”。", "HLAE 配置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            Log("HLAE 配置失败: " + ex.Message);
            MessageBox.Show("HLAE 配置失败：\n" + ex.Message, "HLAE 配置",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            HlaeConfigBtn.IsEnabled = true;
        }
    }

    private void UpdateHlaeUi()
    {
        if (HlaeConfigBtn != null)
            HlaeConfigBtn.Content = HlaeLauncher.IsInstalled(_settings.HlaeDir) ? "HLAE 已配置" : "HLAE 配置";
    }

    private async void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        LaunchGameBtn.IsEnabled = false;
        try
        {
            if (!HlaeLauncher.IsInstalled(HlaeLauncher.ResolveDir(_settings.HlaeDir)))
            {
                if (!await EnsureHlaeAsync(forcePrompt: false)) return;
            }

            var result = HlaeLauncher.Launch(_settings.HlaeDir);
            Log(result.Message);
            if (!result.Ok)
                MessageBox.Show(result.Message, "启动 CS2", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            LaunchGameBtn.IsEnabled = true;
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
        if (_timelineWindow != null) _timelineWindow.WindowState = WindowState.Minimized;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (_timelineWindow == null) return;
        if (WindowState == WindowState.Minimized)
        {
            if (_timelineWindow.WindowState != WindowState.Minimized)
                _timelineWindow.WindowState = WindowState.Minimized;
        }
        else if (_timelineWindow.WindowState == WindowState.Minimized)
        {
            _timelineWindow.WindowState = WindowState.Normal;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    // ---------------- 日志 ----------------

    private void Log(string text)
    {
        if (LogBox == null) return;
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        if (LogBox.Text.Length > 30000)
            LogBox.Text = LogBox.Text[^20000..];
        LogBox.ScrollToEnd();
    }
}



