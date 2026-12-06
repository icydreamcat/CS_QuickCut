using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace CS_QuickCut;

public sealed record VideoExportResult(bool Ok, string? OutputPath, string Message);

/// <summary>
/// Encodes the TGA sequence and audio.wav written by HLAE into an MP4.
/// ffmpeg is looked up next to the application first, then on PATH.
/// </summary>
public static class VideoExporter
{
    public static string? FindFfmpeg()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(beside)) return beside;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    public static string? FindLatestTake(string outputRoot)
    {
        if (!Directory.Exists(outputRoot)) return null;
        return Directory.GetDirectories(outputRoot, "take*")
            .Select(d => (Dir: d, Time: Directory.GetLastWriteTimeUtc(d)))
            .OrderByDescending(x => x.Time)
            .Select(x => x.Dir)
            .FirstOrDefault();
    }

    public static async Task<VideoExportResult> ExportLatestAsync(
        string outputRoot, double fps, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var ffmpeg = FindFfmpeg();
            if (ffmpeg is null)
                return new VideoExportResult(false, null, "找不到 ffmpeg（应位于程序目录 ffmpeg\\ffmpeg.exe）");

            var take = FindLatestTake(outputRoot);
            if (take is null)
                return new VideoExportResult(false, null, "输出目录里没有 take* 文件夹");

            var frames = Directory.GetFiles(take, "*.tga", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (frames.Count == 0)
                return new VideoExportResult(false, null, "take 里没有 TGA 帧");

            var frameDir = Path.GetDirectoryName(frames[0])!;
            var firstName = Path.GetFileNameWithoutExtension(frames[0]);
            if (!int.TryParse(firstName, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                return new VideoExportResult(false, null, "TGA 文件名不是数字序列");

            int digits = firstName.Length;
            string pattern = Path.Combine(frameDir, "%0" + digits + "d.tga");
            var audio = Directory.GetFiles(take, "audio.wav", SearchOption.AllDirectories).FirstOrDefault();

            string output = Path.Combine(take, "cutline.mp4");
            if (File.Exists(output)) output = Path.Combine(take, "cutline-" + DateTime.Now.ToString("HHmmss") + ".mp4");

            var args = new StringBuilder();
            args.Append("-y -hide_banner -loglevel warning ");
            args.Append("-framerate ").Append(fps.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
            // HLAE records two warm-up frames before the requested start tick.
            args.Append("-start_number 2 ");
            args.Append("-i \"").Append(pattern).Append("\" ");
            if (audio is not null) args.Append("-i \"").Append(audio).Append("\" ");
            args.Append("-c:v libx264 -preset medium -crf 18 -pix_fmt yuv420p ");
            if (audio is not null) args.Append("-c:a aac -b:a 192k -shortest ");
            args.Append("-movflags +faststart ");
            args.Append('"').Append(output).Append('"');

            progress?.Report("编码中…");
            var psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                Arguments = args.ToString()
            };

            using var process = Process.Start(psi);
            if (process is null) return new VideoExportResult(false, null, "无法启动 ffmpeg");

            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var stderr = await stderrTask;

            if (process.ExitCode != 0)
                return new VideoExportResult(false, output, "ffmpeg 失败:\n" + Tail(stderr, 1200));
            if (!File.Exists(output) || new FileInfo(output).Length == 0)
                return new VideoExportResult(false, output, "ffmpeg 没有生成有效文件");

            return new VideoExportResult(true, output,
                $"已导出 {frames.Count} 帧 → {Path.GetFileName(output)}");
        }
        catch (OperationCanceledException)
        {
            return new VideoExportResult(false, null, "编码已取消");
        }
        catch (Exception ex)
        {
            return new VideoExportResult(false, null, "编码异常: " + ex.Message);
        }
    }

    private static string Tail(string text, int max)
        => text.Length <= max ? text : text[^max..];
}
