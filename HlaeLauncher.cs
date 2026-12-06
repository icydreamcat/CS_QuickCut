using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace CS_QuickCut;

public sealed record HlaeLaunchResult(bool Ok, string Message);

/// <summary>
/// Locates Steam/CS2 and starts the configured HLAE with the bundled
/// AfxHookSource2 hook. HLAE itself is installed on demand into LocalAppData.
/// </summary>
public static class HlaeLauncher
{
    private const string Cs2Relative = @"game\bin\win64\cs2.exe";

    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CS_QuickCut", "hlae");

    public static bool IsInstalled(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        return File.Exists(Path.Combine(dir, "HLAE.exe"))
               && File.Exists(Path.Combine(dir, "x64", "AfxHookSource2.dll"));
    }

    public static string ResolveDir(string? saved)
    {
        if (IsInstalled(saved)) return saved!;
        if (IsInstalled(DefaultDir)) return DefaultDir;
        string beside = Path.Combine(AppContext.BaseDirectory, "hlae");
        return IsInstalled(beside) ? beside : DefaultDir;
    }

    public static string? FindSteam()
    {
        foreach (string key in new[]
                 {
                     @"HKEY_CURRENT_USER\Software\Valve\Steam",
                     @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
                     @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam"
                 })
        {
            try
            {
                object? value = Registry.GetValue(key, "SteamPath", null)
                                ?? Registry.GetValue(key, "InstallPath", null);
                if (value is string path && !string.IsNullOrWhiteSpace(path))
                {
                    string exe = Path.Combine(path, "steam.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
            catch { }
        }
        return null;
    }

    public static string? FindCs2(string? steamExe)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(steamExe))
            roots.Add(Path.GetDirectoryName(steamExe)!);
        roots.Add(@"C:\Program Files (x86)\Steam");
        roots.Add(@"D:\SteamLibrary");
        roots.Add(@"E:\SteamLibrary");

        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string candidate = Path.Combine(root, Cs2Relative);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }

            try
            {
                string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                foreach (string line in File.ReadLines(vdf))
                {
                    int key = line.IndexOf("\"path\"", StringComparison.OrdinalIgnoreCase);
                    if (key < 0) continue;
                    int first = line.IndexOf('"', key + 6);
                    int last = first < 0 ? -1 : line.IndexOf('"', first + 1);
                    if (first < 0 || last < 0) continue;
                    string library = line[(first + 1)..last].Replace(@"\\", @"\");
                    string candidate = Path.Combine(library, Cs2Relative);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }
        }
        return null;
    }

    public static HlaeLaunchResult Launch(string? hlaeDir)
    {
        string dir = ResolveDir(hlaeDir);
        if (!IsInstalled(dir))
            return new HlaeLaunchResult(false, "还没有配置 HLAE，请先点击“HLAE 配置”");

        string hlae = Path.Combine(dir, "HLAE.exe");
        string hook = Path.Combine(dir, "x64", "AfxHookSource2.dll");

        if (Process.GetProcessesByName("cs2").Length > 0)
            return new HlaeLaunchResult(false, "CS2 已在运行，请先关闭游戏再启动 HLAE");

        string? steam = FindSteam();
        if (steam is null)
            return new HlaeLaunchResult(false, "找不到 Steam，请先安装并登录 Steam");

        if (Process.GetProcessesByName("steam").Length == 0)
        {
            try
            {
                Process.Start(new ProcessStartInfo(steam, "-silent") { UseShellExecute = true });
                Thread.Sleep(6000);
            }
            catch (Exception ex)
            {
                return new HlaeLaunchResult(false, "启动 Steam 失败: " + ex.Message);
            }
        }

        string? cs2 = FindCs2(steam);
        if (cs2 is null)
            return new HlaeLaunchResult(false, "找不到 CS2 安装目录，请确认 Steam 中已安装 Counter-Strike 2");

        string steamRoot = Path.GetDirectoryName(steam)!;
        var args = new StringBuilder();
        args.Append("-customLoader -autoStart -noGui ");
        args.Append("-programPath \"").Append(cs2).Append("\" ");
        args.Append("-cmdLine \"-steam -insecure -console -condebug\" ");
        args.Append("-hookDllPath \"").Append(hook).Append("\" ");
        args.Append("-addEnv \"SteamPath=").Append(steamRoot).Append("\" ");
        args.Append("-addEnv \"SteamClientLaunch=1\" ");
        args.Append("-addEnv \"SteamGameId=730\" ");
        args.Append("-addEnv \"SteamAppId=730\" ");
        args.Append("-addEnv \"SteamOverlayGameId=730\"");

        try
        {
            var psi = new ProcessStartInfo(hlae)
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = args.ToString()
            };
            Process.Start(psi);
            return new HlaeLaunchResult(true, "已启动 HLAE，等待 CS2 注入完成");
        }
        catch (Exception ex)
        {
            return new HlaeLaunchResult(false, "启动 HLAE 失败: " + ex.Message);
        }
    }
}
