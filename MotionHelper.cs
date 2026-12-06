using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CS_QuickCut;

/// <summary>
/// 60fps 窗口滑动：quintic ease-out，直接 SetWindowPos，避免 WPF Window.Left 动画的卡顿。
/// </summary>
public static class MotionHelper
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public static void AnimateTo(Window window, double targetLeft, double targetTop, int durationMs = 300)
    {
        if (!window.IsLoaded)
        {
            window.Left = targetLeft;
            window.Top = targetTop;
            return;
        }

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        double startLeft = window.Left;
        double startTop = window.Top;

        Matrix toDevice = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice
                          ?? Matrix.Identity;
        var clock = Stopwatch.StartNew();

        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(8),
        };

        timer.Tick += (_, _) =>
        {
            double t = Math.Min(1.0, clock.Elapsed.TotalMilliseconds / durationMs);
            double eased = 1 - Math.Pow(1 - t, 5); // quintic ease-out

            double left = startLeft + (targetLeft - startLeft) * eased;
            double top = startTop + (targetTop - startTop) * eased;

            int px = (int)Math.Round(left * toDevice.M11);
            int py = (int)Math.Round(top * toDevice.M22);
            SetWindowPos(hwnd, IntPtr.Zero, px, py, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

            if (t >= 1)
            {
                timer.Stop();
                window.Left = targetLeft;
                window.Top = targetTop;
            }
        };

        timer.Start();
    }
}
