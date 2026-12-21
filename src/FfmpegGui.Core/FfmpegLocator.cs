using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FfmpegGui.Core;

public static class FfmpegLocator
{
    public static string LocalDir => Path.Combine(SettingsStore.AppDir, "ffmpeg");

    /// <summary>Ищет ffmpeg/ffprobe: рядом с программой, в подпапке ffmpeg, затем в PATH.</summary>
    public static FfmpegPaths? Find()
    {
        var dirs = new List<string> { LocalDir, Path.Combine(LocalDir, "bin"), SettingsStore.AppDir };
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        dirs.AddRange(path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => d.Trim('"')));
        foreach (var d in dirs)
        {
            try
            {
                var f = Path.Combine(d, "ffmpeg.exe");
                var p = Path.Combine(d, "ffprobe.exe");
                if (File.Exists(f) && File.Exists(p)) return new FfmpegPaths(f, p, d);
            }
            catch { }
        }
        return null;
    }

    /// <summary>Скачивает сборку ffmpeg (GPL, с x264/x265/NVENC) с GitHub и кладёт ffmpeg.exe/ffprobe.exe в папку ffmpeg рядом с программой.</summary>
    public static async Task DownloadAsync(IProgress<(string Message, double Percent)>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ffmpeg-gui-win");
        progress?.Report(("Поиск сборки ffmpeg…", 0));

        var json = await http.GetStringAsync("https://api.github.com/repos/FFmpeg-Builds/FFmpeg-Builds/releases/latest", ct);
        using var doc = JsonDocument.Parse(json);

        // Берём самую "старую" из стабильных веток (ffmpeg-nX.Y-latest-win64-gpl-X.Y.zip): она совместима с большим числом драйверов NVIDIA.
        var rx = new Regex(@"^ffmpeg-n(\d+)\.(\d+)-latest-win64-gpl-[\d.]+\.zip$");
        string? url = null;
        long size = 0;
        Version? best = null;
        string? masterUrl = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name == "ffmpeg-master-latest-win64-gpl.zip")
                masterUrl = a.GetProperty("browser_download_url").GetString();
            var m = rx.Match(name);
            if (!m.Success) continue;
            var v = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
            if (best == null || v < best)
            {
                best = v;
                url = a.GetProperty("browser_download_url").GetString();
                size = a.GetProperty("size").GetInt64();
            }
        }
        url ??= masterUrl ?? throw new InvalidOperationException("Не найдена подходящая сборка ffmpeg для Windows x64.");

        var tmp = Path.Combine(Path.GetTempPath(), "ffmpeg-gui-win-ffmpeg.zip");
        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(tmp);
            var buf = new byte[81920];
            long read = 0;
            int n;
            var lastPct = -1;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                read += n;
                if (total > 0)
                {
                    var pct = (int)(read * 100 / total);
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        progress?.Report(($"Скачивание ffmpeg ({Format.Size(read)} из {Format.Size(total)})", pct));
                    }
                }
            }
        }

        progress?.Report(("Распаковка…", 100));
        Directory.CreateDirectory(LocalDir);
        using (var zip = ZipFile.OpenRead(tmp))
        {
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                    e.FullName.EndsWith("/bin/ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                {
                    e.ExtractToFile(Path.Combine(LocalDir, e.Name), true);
                }
            }
        }
        try { File.Delete(tmp); } catch { }
        progress?.Report(("ffmpeg установлен", 100));
    }
}
