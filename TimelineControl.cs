using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CS_QuickCut;

public sealed class TimelineKey
{
    public int Tick { get; init; }
    public bool Camera { get; init; }
    public bool Dof { get; init; }
    public object? Tag { get; init; }
}

/// <summary>
/// 单轴时间轴：相机关键帧和 DOF 关键帧共轴显示，不拆轨道。
/// 左键点击/拖动 = seek；滚轮 = 缩放；右键拖动 = 平移。
/// 视觉与 App.xaml 的 token 对齐：薄荷表面 + 深森林墨 + 珊瑚段落。
/// </summary>
public sealed class TimelineControl : FrameworkElement
{
    // ---- palette (mirrors App.xaml tokens) ----
    private static readonly Brush AxisBrush = Frozen(0xC9, 0xDB, 0xD2);
    private static readonly Brush GridBrush = Frozen(0x16, 0x33, 0x2B, 0x14);
    private static readonly Brush LabelBrush = Frozen(0x5C, 0x71, 0x68);
    private static readonly Brush LabelStrongBrush = Frozen(0x34, 0x51, 0x49);
    private static readonly Brush InkBrush = Frozen(0x16, 0x33, 0x2B);
    private static readonly Brush AccentBrush = Frozen(0xE4, 0x79, 0x5A);
    private static readonly Brush AccentSoftBrush = Frozen(0xE4, 0x79, 0x5A, 0x24);
    private static readonly Brush DofBrush = Frozen(0xEE, 0x9E, 0x7E);
    private static readonly Brush SuccessBrush = Frozen(0x2E, 0x9B, 0x72, 0xA6);
    private static readonly Brush DangerBrush = Frozen(0xC2, 0x4F, 0x4F, 0xCC);
    private static readonly Brush HoverBrush = Frozen(0x16, 0x33, 0x2B, 0x40);
    private static readonly Brush HoverPlateBrush = Frozen(0x16, 0x33, 0x2B, 0xF0);
    private static readonly Typeface Mono = new("Cascadia Mono");
    private static readonly Typeface Sans = new("Noto Sans SC");

    private readonly List<TimelineKey> _keys = new();
    private readonly List<TimelineEvent> _events = new();
    private double _viewStart;
    private double _viewEnd = 600;
    private double _total = 600;
    private double _current;
    private int? _inTick;
    private int? _outTick;
    private int _contextTick;
    private bool _draggingSeek;
    private bool _draggingPan;
    private Point _panStart;
    private double _panStartViewStart;
    private double _panStartViewEnd;
    private double _hoverX = double.NaN;

    private const double PadX = 14;
    private const double StatusSize = 10.5;
    private const double RulerSize = 10.5;
    private const double RulerBottom = 24;
    private const double KeyLane = 15;
    private const double DofLane = 27;

    public double Rate { get; set; } = 64;

    public double CurrentTick
    {
        get => _current;
        set { _current = value; InvalidateVisual(); }
    }

    public double TotalTicks
    {
        get => _total;
        set
        {
            _total = Math.Max(1, value);
            if (_viewEnd > _total) _viewEnd = _total;
            if (_viewStart >= _viewEnd) _viewStart = Math.Max(0, _viewEnd - 600);
            InvalidateVisual();
        }
    }

    public double ViewStart => _viewStart;
    public double ViewEnd => _viewEnd;

    public event Action<int>? SeekRequested;
    public event Action? ViewChanged;
    public event Action<TimelineKey?>? KeySelected;
    public event Action<int>? SetInRequested;
    public event Action<int>? SetOutRequested;
    public event Action? ClearSegmentRequested;

    public TimelineControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Hand;

        var menu = new ContextMenu();
        var inItem = new MenuItem { Header = "设为起始点" };
        inItem.Click += (_, _) => SetInRequested?.Invoke(_contextTick);
        var outItem = new MenuItem { Header = "设为终点" };
        outItem.Click += (_, _) => SetOutRequested?.Invoke(_contextTick);
        var clearItem = new MenuItem { Header = "清除段落" };
        clearItem.Click += (_, _) => ClearSegmentRequested?.Invoke();
        menu.Items.Add(inItem);
        menu.Items.Add(outItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(clearItem);
        ContextMenu = menu;
        ContextMenuOpening += (_, _) => _contextTick = (int)Math.Round(TickOf(Mouse.GetPosition(this).X));
    }

    public void SetSegment(int? inTick, int? outTick)
    {
        _inTick = inTick;
        _outTick = outTick;
        InvalidateVisual();
    }

    public void SetKeys(IEnumerable<TimelineKey> keys)
    {
        _keys.Clear();
        _keys.AddRange(keys);
        _keys.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        InvalidateVisual();
    }

    public void SetEvents(IEnumerable<TimelineEvent> events)
    {
        _events.Clear();
        _events.AddRange(events);
        _events.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        InvalidateVisual();
    }

    public void SetView(double start, double end)
    {
        _viewStart = Math.Max(0, start);
        _viewEnd = Math.Max(_viewStart + 1, end);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void FitAll()
    {
        SetView(0, _total);
    }

    public void ZoomIn() => Zoom(0.8);
    public void ZoomOut() => Zoom(1.25);

    public void Zoom(double factor)
    {
        double center = (_viewStart + _viewEnd) / 2;
        double span = (_viewEnd - _viewStart) * factor;
        span = Math.Max(32, Math.Min(_total, span));
        double start = Math.Max(0, Math.Min(_total - span, center - span / 2));
        SetView(start, start + span);
    }

    private double XOf(double tick)
    {
        double w = Math.Max(1, ActualWidth - PadX * 2);
        return PadX + (tick - _viewStart) / Math.Max(1, _viewEnd - _viewStart) * w;
    }

    private double TickOf(double x)
    {
        double w = Math.Max(1, ActualWidth - PadX * 2);
        return _viewStart + (x - PadX) / w * (_viewEnd - _viewStart);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double rulerY = h - RulerBottom;
        double right = w - PadX;

        double span = Math.Max(1, _viewEnd - _viewStart);
        double step = TimeStep(span, Rate);
        double first = Math.Ceiling(_viewStart / step) * step;

        // ---- segment band ----
        if (_inTick.HasValue)
        {
            double ix = XOf(_inTick.Value);
            double ox = _outTick.HasValue && _outTick.Value > _inTick.Value ? XOf(_outTick.Value) : ix;
            if (ox > ix)
            {
                dc.DrawRoundedRectangle(AccentSoftBrush, null,
                    new Rect(ix, 4, ox - ix, rulerY - 4), 6, 6);
            }
        }

        // ---- grid + ticks ----
        var axisPen = new Pen(AxisBrush, 1);
        var gridPen = new Pen(GridBrush, 1);
        var minorPen = new Pen(AxisBrush, 1);

        for (double t = first; t <= _viewEnd; t += step)
        {
            double x = XOf(t);
            dc.DrawLine(gridPen, new Point(x, 6), new Point(x, rulerY));
            dc.DrawLine(axisPen, new Point(x, rulerY), new Point(x, rulerY + 5));

            var label = Text(TickTime.Format(t / Math.Max(1, Rate)), RulerSize, LabelBrush, dpi);
            double lx = Math.Clamp(x - label.Width / 2, PadX, right - label.Width);
            dc.DrawText(label, new Point(lx, rulerY + 7));

            for (int i = 1; i < 5; i++)
            {
                double mx = XOf(t + step * i / 5.0);
                if (mx > right) break;
                dc.DrawLine(minorPen, new Point(mx, rulerY + 1), new Point(mx, rulerY + 4));
            }
        }

        dc.DrawLine(axisPen, new Point(PadX, rulerY + 5), new Point(right, rulerY + 5));

        // ---- event markers ----
        var successPen = new Pen(SuccessBrush, 1);
        foreach (var ev in _events)
        {
            if (ev.Tick < _viewStart - step || ev.Tick > _viewEnd + step) continue;
            double ex = XOf(ev.Tick);
            switch (ev.Kind)
            {
                case "round_start":
                    dc.DrawLine(successPen, new Point(ex, 18), new Point(ex, rulerY));
                    dc.DrawEllipse(SuccessBrush, null, new Point(ex, 16), 2.4, 2.4);
                    break;
                case "round_end":
                    dc.DrawLine(successPen, new Point(ex, 18), new Point(ex, rulerY));
                    break;
                case "player_death":
                    dc.DrawEllipse(DangerBrush, null, new Point(ex, 10), 2.6, 2.6);
                    break;
            }
        }

        // ---- keys ----
        foreach (var key in _keys)
        {
            if (key.Tick < _viewStart - step || key.Tick > _viewEnd + step) continue;
            double x = XOf(key.Tick);
            if (key.Dof)
                dc.DrawEllipse(DofBrush, null, new Point(x, DofLane), 3, 3);
            if (key.Camera)
                DrawDiamond(dc, new Point(x, KeyLane), 4.2);
        }

        // ---- in / out markers ----
        if (_inTick.HasValue)
        {
            double ix = XOf(_inTick.Value);
            dc.DrawLine(new Pen(InkBrush, 2), new Point(ix, 6), new Point(ix, rulerY));
            dc.DrawRoundedRectangle(InkBrush, null, new Rect(ix - 2.5, 4, 5, 11), 2.5, 2.5);
            if (_outTick.HasValue && _outTick.Value > _inTick.Value)
            {
                double ox = XOf(_outTick.Value);
                dc.DrawLine(new Pen(AccentBrush, 2), new Point(ox, 6), new Point(ox, rulerY));
                dc.DrawRoundedRectangle(AccentBrush, null, new Rect(ox - 2.5, 4, 5, 11), 2.5, 2.5);
            }
        }

        // ---- playhead ----
        double px = XOf(_current);
        if (px >= PadX - 4 && px <= right + 4)
        {
            dc.DrawLine(new Pen(InkBrush, 1.5), new Point(px, 6), new Point(px, rulerY));
            dc.DrawRoundedRectangle(InkBrush, null, new Rect(px - 3.5, 2, 7, 10), 3.5, 3.5);
        }

        // ---- hover guide ----
        if (!double.IsNaN(_hoverX) && _hoverX >= PadX && _hoverX <= right && !_draggingSeek)
        {
            var dash = new Pen(HoverBrush, 1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(dash, new Point(Math.Round(_hoverX) + 0.5, 6), new Point(Math.Round(_hoverX) + 0.5, rulerY));

            var tip = Text(TickTime.Format(TickOf(_hoverX) / Math.Max(1, Rate)), 10, Brushes.White, dpi);
            double tw = tip.Width + 16;
            double tx = Math.Clamp(_hoverX + 8, PadX, right - tw);
            dc.DrawRoundedRectangle(HoverPlateBrush, null, new Rect(tx, 2, tw, 18), 6, 6);
            dc.DrawText(tip, new Point(tx + 8, 5));
        }

        // ---- status readout (top-left, above the lanes) ----
        var tickLabel = Text($"TICK {_current:0}", StatusSize, LabelBrush, dpi);
        dc.DrawText(tickLabel, new Point(PadX, 4));
        var dot = Text("·", StatusSize, LabelBrush, dpi);
        dc.DrawText(dot, new Point(PadX + tickLabel.Width + 6, 4));
        var timeLabel = Text(TickTime.Format(_current / Math.Max(1, Rate)), StatusSize, LabelStrongBrush, dpi);
        dc.DrawText(timeLabel, new Point(PadX + tickLabel.Width + 14, 4));
    }

    private static void DrawDiamond(DrawingContext dc, Point center, double radius)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - radius), true, true);
            ctx.LineTo(new Point(center.X + radius, center.Y), true, false);
            ctx.LineTo(new Point(center.X, center.Y + radius), true, false);
            ctx.LineTo(new Point(center.X - radius, center.Y), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(InkBrush, null, geometry);
    }

    private static FormattedText Text(string text, double size, Brush brush, double dpi) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Mono, size, brush, dpi);

    /// <summary>时间对齐的刻度步长：让 ruler 标签落在整秒/整分上。</summary>
    private static double TimeStep(double spanTicks, double rate)
    {
        double spanSeconds = spanTicks / Math.Max(1, rate);
        double raw = spanSeconds / 6.0;
        double sec = raw <= 0.25 ? 0.25
            : raw <= 0.5 ? 0.5
            : raw <= 1 ? 1
            : raw <= 2 ? 2
            : raw <= 5 ? 5
            : raw <= 10 ? 10
            : raw <= 15 ? 15
            : raw <= 30 ? 30
            : raw <= 60 ? 60
            : raw <= 120 ? 120
            : raw <= 300 ? 300
            : raw <= 600 ? 600
            : raw <= 1200 ? 1200
            : raw <= 1800 ? 1800
            : Math.Ceiling(raw / 600) * 600;
        return sec * Math.Max(1, rate);
    }

    private static Brush Frozen(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var pos = e.GetPosition(this);
        var hit = HitKey(pos);
        if (hit != null)
        {
            KeySelected?.Invoke(hit);
            return;
        }

        _draggingSeek = true;
        CaptureMouse();
        SeekTo(pos.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);

        if (_draggingSeek)
        {
            SeekTo(pos.X);
            return;
        }
        if (_draggingPan)
        {
            double dx = pos.X - _panStart.X;
            double span = _panStartViewEnd - _panStartViewStart;
            double tickDelta = -dx / Math.Max(1, ActualWidth - PadX * 2) * span;
            double start = Math.Max(0, Math.Min(_total - span, _panStartViewStart + tickDelta));
            SetView(start, start + span);
            return;
        }

        _hoverX = pos.X;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverX = double.NaN;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_draggingSeek)
        {
            _draggingSeek = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            _draggingPan = true;
            _panStart = e.GetPosition(this);
            _panStartViewStart = _viewStart;
            _panStartViewEnd = _viewEnd;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && _draggingPan)
        {
            _draggingPan = false;
            ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        double mouseTick = TickOf(e.GetPosition(this).X);
        double span = _viewEnd - _viewStart;
        double factor = e.Delta > 0 ? 0.8 : 1.25;
        double newSpan = Math.Max(32, Math.Min(_total, span * factor));
        double ratio = (mouseTick - _viewStart) / Math.Max(1, span);
        double start = mouseTick - ratio * newSpan;
        start = Math.Max(0, Math.Min(_total - newSpan, start));
        SetView(start, start + newSpan);
    }

    private void SeekTo(double x)
    {
        int tick = (int)Math.Round(TickOf(x));
        tick = Math.Max(0, tick);
        CurrentTick = tick;
        SeekRequested?.Invoke(tick);
    }

    private TimelineKey? HitKey(Point pos)
    {
        TimelineKey? best = null;
        double bestDist = 8;
        foreach (var key in _keys)
        {
            double x = XOf(key.Tick);
            double d = Math.Abs(x - pos.X);
            if (d < bestDist)
            {
                bestDist = d;
                best = key;
            }
        }
        return best;
    }
}
