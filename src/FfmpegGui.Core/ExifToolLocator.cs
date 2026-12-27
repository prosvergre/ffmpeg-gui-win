using System.IO.Compression;
using System.Text.RegularExpressions;

namespace FfmpegGui.Core;

/// <summary>ExifTool: поиск и скачивание с SourceForge (на GitHub лежат только исходники).</summary>
public static class ExifToolLocator
{
    public static string LocalDir => Path.Combine(SettingsStore.AppDir, "exiftool");

    public static string? Find()
    {
        var dirs = new List<string> { LocalDir, SettingsStore.AppDir };
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        dirs.AddRange(path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => d.Trim('"')));
        foreach (var d in dirs)
        {
            try
            {
                var f = Path.Combine(d, "exiftool.exe");
                if (File.Exists(f)) return f;
            }
            catch { }
        }
        return null;
    }

    static async Task<string> LatestVersionAsync(HttpClient http, CancellationToken ct)
    {
        // 1) лента файлов проекта на SourceForge; 2) ver.txt на сайте автора; 3) известная версия
        try
        {
            var rss = await http.GetStringAsync("https://sourceforge.net/projects/exiftool/rss?path=/", ct);
            Version? best = null;
            foreach (Match m in Regex.Matches(rss, @"exiftool-(\d+\.\d+)_64\.zip"))
            {
                if (Version.TryParse(m.Groups[1].Value, out var v) && (best == null || v > best)) best = v;
            }
            if (best != null) return $"{best.Major}.{best.Minor:00}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        try
        {
            var v = (await http.GetStringAsync("https://exiftool.org/ver.txt", ct)).Trim();
            if (Regex.IsMatch(v, @"^\d+\.\d+$")) return v;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return "13.71";
    }

    public static async Task DownloadAsync(IProgress<(string Message, double Percent)>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Wget/1.21.4"); // SourceForge отдаёт прямое перенаправление, а не страницу
        progress?.Report(("Поиск версии ExifTool…", 0));
        var ver = await LatestVersionAsync(http, ct);
        var url = $"https://sourceforge.net/projects/exiftool/files/exiftool-{ver}_64.zip/download";

        var tmp = Path.Combine(Path.GetTempPath(), "ffmpeg-gui-win-exiftool.zip");
        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(tmp);
            var buf = new byte[81920];
            long read = 0;
            int n;
            var last = -1;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                read += n;
                var pct = total > 0 ? (int)(read * 100 / total) : 0;
                if (pct != last) { last = pct; progress?.Report(($"Скачивание ExifTool {ver} ({Format.Size(read)})", pct)); }
            }
        }

        using (var fs = File.OpenRead(tmp))
        {
            var sig = new byte[2];
            if (fs.Read(sig, 0, 2) != 2 || sig[0] != (byte)'P' || sig[1] != (byte)'K')
                throw new InvalidOperationException("SourceForge вернул не архив (возможно, нужна другая ссылка или нет доступа).");
        }

        progress?.Report(("Распаковка…", 100));
        if (Directory.Exists(LocalDir)) Directory.Delete(LocalDir, true);
        Directory.CreateDirectory(LocalDir);
        using (var zip = ZipFile.OpenRead(tmp))
        {
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue; // каталог
                var rel = e.FullName.Replace('\\', '/');
                var slash = rel.IndexOf('/');
                rel = slash >= 0 ? rel[(slash + 1)..] : rel; // убираем верхнюю папку exiftool-13.71_64/
                if (rel.Equals("exiftool(-k).exe", StringComparison.OrdinalIgnoreCase)) rel = "exiftool.exe"; // версия без паузы по окончании
                var dest = Path.Combine(LocalDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, true);
            }
        }
        try { File.Delete(tmp); } catch { }
        if (!File.Exists(Path.Combine(LocalDir, "exiftool.exe")))
            throw new InvalidOperationException("В архиве не найден exiftool(-k).exe");
        progress?.Report(("ExifTool установлен", 100));
    }
}
