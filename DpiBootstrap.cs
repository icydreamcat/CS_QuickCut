using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CS_QuickCut;

/// <summary>
/// DPI 感知必须在 WPF 初始化之前设置；通过 dotnet 宿主启动时 manifest 不生效，
/// 所以用 module initializer 抢在 Main 之前调用 PerMonitorV2。
/// </summary>
internal static class DpiBootstrap
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int value);

    [ModuleInitializer]
    internal static void Init()
    {
        try
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
            if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
                SetProcessDpiAwareness(2);
        }
        catch
        {
            try { SetProcessDpiAwareness(2); } catch { }
        }
    }
}
