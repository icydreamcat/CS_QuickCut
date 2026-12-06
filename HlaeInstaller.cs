using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace CS_QuickCut;

/// <summary>
/// Downloads the CS_QuickCut HLAE bundle (official HLAE + HLVE-enabled hook)
/// only after the user explicitly confirms. Installs under LocalAppData.
/// </summary>
public static class HlaeInstaller
{
    public const string Version = "2.193.2";
    public const string DownloadUrl =
        "https://github.com/icydreamcat/CS_QuickCut/releases/download/hlae-2.193.2-cs/CS_QuickCut-HLAE.zip";

    public static async Task DownloadAndInstallAsync(
        string targetDir, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string parent = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parent);

        string zip = Path.Combine(parent, "hlae-download.zip");
        string staging = Path.Combine(parent, "hlae-staging");
        if (File.Exists(zip)) File.Delete(zip);
        if (Directory.Exists(staging)) Directory.Delete(staging, true);

        progress?.Report("正在下载 HLAE…");
        using (var http = new HttpClient())
        {
            http.Timeout = TimeSpan.FromMinutes(5);
            using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(zip);
            await input.CopyToAsync(output, ct);
        }

        progress?.Report("正在解压 HLAE…");
        ZipFile.ExtractToDirectory(zip, staging, true);

        string? hlae = Directory.GetFiles(staging, "HLAE.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (hlae is null)
            throw new InvalidDataException("下载包中找不到 HLAE.exe");

        string root = Path.GetDirectoryName(hlae)!;
        string hook = Path.Combine(root, "x64", "AfxHookSource2.dll");
        if (!File.Exists(hook))
            throw new InvalidDataException("下载包缺少 x64\\AfxHookSource2.dll");

        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file);
            string destination = Path.Combine(targetDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, true);
        }

        try { File.Delete(zip); } catch { }
        try { Directory.Delete(staging, true); } catch { }

        if (!HlaeLauncher.IsInstalled(targetDir))
            throw new InvalidDataException("HLAE 安装后校验失败");
        progress?.Report("HLAE 配置完成");
    }
}
