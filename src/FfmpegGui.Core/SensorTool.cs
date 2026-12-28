using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace FfmpegGui.Core;

/// <summary>
/// LibreHardwareMonitor (свободная лицензия MPL-2.0, портативный, установка не нужна) как источник температуры.
/// Скачивается с GitHub в папку tools\LibreHardwareMonitor рядом с программой.
/// </summary>
public static class SensorTool
{
    public static string Dir => Path.Combine(SettingsStore.AppDir, "tools", "LibreHardwareMonitor");
    public static string ExePath => Path.Combine(Dir, "LibreHardwareMonitor.exe");
    public static bool Installed => File.Exists(ExePath);
    public static bool IsRunning => Process.GetProcessesByName("LibreHardwareMonitor").Length > 0;

    public static async Task DownloadAsync(IProgress<(string Message, double Percent)>? progress, CancellationToken ct)
    {
        if (IsRunning) throw new InvalidOperationException("Закройте LibreHardwareMonitor и повторите.");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ffmpeg-gui-win");
        progress?.Report(("Поиск последней версии LibreHardwareMonitor…", 0));
        var json = await http.GetStringAsync("https://api.github.com/repos/LibreHardwareMonitor/LibreHardwareMonitor/releases/latest", ct);
        using var doc = JsonDocument.Parse(json);

        // сборка для .NET Framework 4.7.2 (есть в Windows 10/11) — без установки дополнительных компонентов
        string? url = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.Equals("LibreHardwareMonitor.zip", StringComparison.OrdinalIgnoreCase))
            {
                url = a.GetProperty("browser_download_url").GetString();
                break;
            }
        }
        if (url == null) throw new InvalidOperationException("Не найден архив LibreHardwareMonitor.zip в последнем релизе.");

        var tmp = Path.Combine(Path.GetTempPath(), "ffmpeg-gui-win-lhm.zip");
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
                if (pct != last) { last = pct; progress?.Report(($"Скачивание LibreHardwareMonitor ({Format.Size(read)})", pct)); }
            }
        }

        progress?.Report(("Распаковка…", 100));
        Directory.CreateDirectory(Dir);
        using (var zip = ZipFile.OpenRead(tmp))
        {
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue;
                var ext = Path.GetExtension(e.Name).ToLowerInvariant();
                if (ext is ".pdb" or ".xml") continue; // отладочные файлы не нужны
                var dest = Path.Combine(Dir, e.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, true);
            }
        }
        try { File.Delete(tmp); } catch { }

        // настройки по умолчанию: запуск в трее и включённый веб-сервер (если файла настроек ещё нет)
        var cfg = Path.Combine(Dir, "LibreHardwareMonitor.config");
        if (!File.Exists(cfg))
        {
            File.WriteAllText(cfg, """
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <appSettings>
    <add key="startMinMenuItem" value="true" />
    <add key="minTrayMenuItem" value="true" />
    <add key="minCloseMenuItem" value="true" />
    <add key="runWebServerMenuItem" value="true" />
    <add key="listenerPort" value="8085" />
  </appSettings>
</configuration>
""");
        }
        if (!Installed) throw new InvalidOperationException("В архиве не найден LibreHardwareMonitor.exe");
        progress?.Report(("LibreHardwareMonitor установлен", 100));
    }

    /// <summary>Запускает датчик с правами администратора (нужны для чтения температуры процессора). Возвращает текст ошибки или null.</summary>
    public static string? Launch()
    {
        try
        {
            Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Dir });
            return null;
        }
        catch (Win32Exception) { return "Запуск отменён (запрос UAC не подтверждён)."; }
        catch (Exception ex) { return ex.Message; }
    }
}
