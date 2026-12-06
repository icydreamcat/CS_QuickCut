using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace CS_QuickCut;

public partial class EngineDofWindow : Window
{
    private const double RangeMin = 10;
    private const double RangeMax = 10000;
    private const double MinGapT = 0.02;

    private readonly Func<string, Task> _exec;
    private readonly DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool _ready;

    // 0..1 positions on an exponential distance axis.
    private double _lowT = TFromDistance(60);
    private double _highT = TFromDistance(600);

    public EngineDofWindow(Func<string, Task> exec)
    {
        InitializeComponent();
        _exec = exec;
        _ready = true;
        UpdateRangeVisual();
        _applyTimer.Tick += async (_, _) =>
        {
            _applyTimer.Stop();
            await ApplyAsync();
        };
    }

    private static double TFromDistance(double distance)
    {
        distance = Math.Clamp(distance, RangeMin, RangeMax);
        return Math.Log(distance / RangeMin) / Math.Log(RangeMax / RangeMin);
    }

    private static double DistanceFromT(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return RangeMin * Math.Pow(RangeMax / RangeMin, t);
    }

    private double RangeLow => DistanceFromT(_lowT);
    private double RangeHigh => DistanceFromT(_highT);

    private void ScheduleApply()
    {
        if (!_ready) return;
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private double TransitionDistance =>
        2000.0 - (StrengthSlider.Value / 100.0) * (2000.0 - 80.0);

    private async Task ApplyAsync()
    {
        try
        {
            await _exec("sv_cheats 1");
            await _exec($"r_dof_override {(EnableCheck.IsChecked == true ? 1 : 0)}");
            if (EnableCheck.IsChecked != true) return;

            double nearCrisp = Math.Round(RangeLow);
            double farCrisp = Math.Round(RangeHigh);
            double transition = Math.Round(TransitionDistance);
            double farBlurry = farCrisp + transition;
            double nearBlurry = nearCrisp - transition;

            await _exec($"r_dof_override_near_crisp {nearCrisp.ToString("0", CultureInfo.InvariantCulture)}");
            await _exec($"r_dof_override_far_crisp {farCrisp.ToString("0", CultureInfo.InvariantCulture)}");
            await _exec($"r_dof_override_near_blurry {nearBlurry.ToString("0", CultureInfo.InvariantCulture)}");
            await _exec($"r_dof_override_far_blurry {farBlurry.ToString("0", CultureInfo.InvariantCulture)}");
            await _exec("r_dof_override_tilt_to_ground 0.5");
        }
        catch { }
    }

    private static string FormatDistance(double distance)
    {
        return distance >= 1000
            ? (distance / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k u"
            : distance.ToString("0", CultureInfo.InvariantCulture) + " u";
    }

    private void UpdateRangeVisual()
    {
        if (!_ready) return;

        double width = Math.Max(1, RangeGrid.ActualWidth - LowThumb.Width);
        LowThumb.Margin = new Thickness(_lowT * width, 0, 0, 0);
        HighThumb.Margin = new Thickness(_highT * width, 0, 0, 0);
        RangeFill.Margin = new Thickness(_lowT * width, 0, 0, 0);
        RangeFill.Width = Math.Max(0, (_highT - _lowT) * width);

        RangeInfo.Text = $"{FormatDistance(RangeLow)} — {FormatDistance(RangeHigh)}";
        StrengthVal.Text = StrengthSlider.Value.ToString("0", CultureInfo.InvariantCulture);
    }

    private void LowThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double width = Math.Max(1, RangeGrid.ActualWidth - LowThumb.Width);
        _lowT = Math.Clamp(_lowT + e.HorizontalChange / width, 0, _highT - MinGapT);
        UpdateRangeVisual();
        ScheduleApply();
    }

    private void HighThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double width = Math.Max(1, RangeGrid.ActualWidth - HighThumb.Width);
        _highT = Math.Clamp(_highT + e.HorizontalChange / width, _lowT + MinGapT, 1);
        UpdateRangeVisual();
        ScheduleApply();
    }

    private void RangeGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateRangeVisual();
    private void Strength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { UpdateRangeVisual(); ScheduleApply(); }
    private void Enable_Changed(object sender, RoutedEventArgs e) => ScheduleApply();
    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
