using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CS_QuickCut;

public partial class App : Application
{
    private static Mutex? _singleInstance;
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    public App()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        _singleInstance = new Mutex(true, @"Local\CS_QuickCut_SingleInstance", out bool created);
        if (!created)
        {
            Shutdown();
            return;
        }

        // WPF 会往 TEMP 下写光标/字体缓存；受限账户或清理过的 TEMP 会直接让控件初始化失败。
        try
        {
            string temp = Path.Combine(AppContext.BaseDirectory, "temp");
            Directory.CreateDirectory(temp);
            Environment.SetEnvironmentVariable("TEMP", temp);
            Environment.SetEnvironmentVariable("TMP", temp);
        }
        catch { }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), e.ExceptionObject?.ToString() ?? "null"); } catch { }
        };
        DispatcherUnhandledException += (_, e) =>
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), e.Exception.ToString()); } catch { }
        };
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        // 离线自检：只构造并布局窗口，不显示、不连管道。
        if (e.Args.Contains("--selftest"))
        {
            var window = new MainWindow();
            window.Measure(new Size(400, 620));
            window.Arrange(new Rect(0, 0, 400, 620));
            Environment.Exit(0);
            return;
        }

        // 离屏截图：窗口放到屏幕外显示一帧，渲染成 PNG 后退出。
        int shotIndex = Array.IndexOf(e.Args, "--shot");
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            string path = e.Args[shotIndex + 1];
            try
            {
                var window = new MainWindow
                {
                    Left = -4000,
                    Top = -4000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                window.Show();
                window.UpdateLayout();

                var content = (Visual)window.Content;
                var rtb = new RenderTargetBitmap(
                    (int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(content);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(path))
                    encoder.Save(fs);

                window.Close();
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(path + ".err.txt", ex.ToString()); } catch { }
                Environment.Exit(2);
            }
            return;
        }

        base.OnStartup(e);
    }
}




