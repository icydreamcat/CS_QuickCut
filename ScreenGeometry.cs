using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CS_QuickCut;

/// <summary>
/// Monitor-aware work area in WPF DIPs. Falls back to the primary work area
/// before the HWND exists.
/// </summary>
public static class ScreenGeometry
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    public static Rect GetWorkArea(Window window)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                IntPtr monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    var source = PresentationSource.FromVisual(window);
                    if (source?.CompositionTarget != null)
                    {
                        var m = source.CompositionTarget.TransformFromDevice;
                        Point a = m.Transform(new Point(info.rcWork.Left, info.rcWork.Top));
                        Point b = m.Transform(new Point(info.rcWork.Right, info.rcWork.Bottom));
                        return new Rect(a, b);
                    }
                }
            }
        }
        catch { }
        return SystemParameters.WorkArea;
    }
}
