using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CS_QuickCut;

/// <summary>全局热键（RegisterHotKey），窗口不需要焦点也能触发。</summary>
public sealed class HotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly List<int> _registered = new();

    public event Action<int>? Pressed;

    public HotkeyManager(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("窗口句柄尚未创建");
        _source.AddHook(WndProc);
    }

    public bool Register(int id, uint virtualKey)
    {
        if (RegisterHotKey(_source.Handle, id, ModNoRepeat, virtualKey))
        {
            _registered.Add(id);
            return true;
        }
        return false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            Pressed?.Invoke(wParam.ToInt32());
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (int id in _registered)
            UnregisterHotKey(_source.Handle, id);
        _registered.Clear();
        _source.RemoveHook(WndProc);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
