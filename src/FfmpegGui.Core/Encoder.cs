using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FfmpegGui.Core;

public sealed record JobProgress(double Percent, TimeSpan? Eta, double Speed);

public sealed class EncodeResult
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public long OutputSize { get; init; }
}

public static class Encoder
{
    /// <summary>Кодирует во временный файл partPath. Итоговое имя и даты выставляет OutputNaming.Finalize.</summary>
    public static async Task<EncodeResult> RunAsync(
        string ffmpeg, MediaInfo info, string partPath, IReadOnlyList<string> args, bool lowPriority,
        Action<JobProgress>? onProgress, CancellationToken ct)
    {
        using var p = new Process { StartInfo = ProcessUtil.CreateStartInfo(ffmpeg, args) };

        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };

        double outSec = 0, speed = 0;
        p.OutputDataReceived += (_, e) =>
        {
            var line = e.Data;
            if (string.IsNullOrEmpty(line)) return;
            var idx = line.IndexOf('=');
            if (idx <= 0) return;
            var key = line[..idx];
            var val = line[(idx + 1)..].Trim();
            if (key == "out_time_us" || key == "out_time_ms")
            {
                if (long.TryParse(val, out var us) && us >= 0) outSec = us / 1e6;
            }
            else if (key == "speed")
            {
                speed = val.EndsWith('x') && double.TryParse(val.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sp) ? sp : 0;
            }
            else if (key == "progress")
            {
                var pct = info.DurationSec > 0 ? Math.Clamp(outSec / info.DurationSec * 100, 0, 100) : 0;
                TimeSpan? eta = speed > 0 && info.DurationSec > 0
                    ? TimeSpan.FromSeconds(Math.Max(0, info.DurationSec - outSec) / speed)
                    : null;
                onProgress?.Invoke(new JobProgress(pct, eta, speed));
            }
        };

        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            return new EncodeResult { Error = "Не удалось запустить ffmpeg: " + ex.Message };
        }
        ThermalGuard.Register(p);
        if (lowPriority)
        {
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        await p.WaitForExitAsync(CancellationToken.None);
        p.WaitForExit(); // дочитать потоки вывода
        ThermalGuard.Unregister(p);

        if (ct.IsCancellationRequested)
        {
            TryDelete(partPath);
            return new EncodeResult { Cancelled = true };
        }

        if (p.ExitCode != 0 || !File.Exists(partPath))
        {
            TryDelete(partPath);
            string text;
            lock (err) text = err.ToString();
            var tail = string.Join("\n", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(6));
            return new EncodeResult { Error = $"ffmpeg завершился с кодом {p.ExitCode}\n{tail}" };
        }

        return new EncodeResult { Success = true, OutputSize = new FileInfo(partPath).Length };
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
