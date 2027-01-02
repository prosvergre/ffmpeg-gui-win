using System.Diagnostics;
using System.Globalization;

namespace FfmpegGui.Core;

/// <summary>Формат времени с точностью 0,1 с: 1:23.4 или 1:02:03.4.</summary>
public static class TimeText
{
    public static string Format(double sec)
    {
        var total = (long)Math.Round(Math.Max(0, sec) * 10);
        var tenth = total % 10;
        var whole = total / 10;
        var h = whole / 3600;
        var m = whole % 3600 / 60;
        var s = whole % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}.{tenth}" : $"{m}:{s:00}.{tenth}";
    }

    public static string Short(double sec)
    {
        var whole = (long)Math.Round(Math.Max(0, sec));
        var h = whole / 3600;
        var m = whole % 3600 / 60;
        var s = whole % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    /// <summary>«83.4», «1:23.4», «1:02:03,4».</summary>
    public static bool TryParse(string? text, out double sec)
    {
        sec = 0;
        var t = (text ?? "").Trim().Replace(',', '.');
        if (t.Length == 0) return false;
        var parts = t.Split(':');
        if (parts.Length > 3) return false;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return false;
            total = total * 60 + v;
        }
        sec = Math.Round(total * 10) / 10;
        return true;
    }
}

/// <summary>Ключевые кадры видео: при нарезке без перекодирования границы возможны только по ним.</summary>
public static class KeyframeIndex
{
    public static async Task<IReadOnlyList<double>?> ProbeAsync(string ffprobe, string file, CancellationToken ct)
    {
        try
        {
            var args = new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0", file };
            var (code, stdout, _) = await ProcessUtil.RunAsync(ffprobe, args, TimeSpan.FromMinutes(5), ct);
            if (code != 0) return null;
            var list = new List<double>();
            foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(',');
                if (parts.Length >= 2 && parts[1].Contains('K') &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) list.Add(t);
            }
            list.Sort();
            return list.Count > 0 ? list : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Начало — ближайший ключевой кадр не позже заданного, конец — ближайший не раньше заданного.</summary>
    public static (double Start, double End) Snap(IReadOnlyList<double> keys, double start, double end, double duration)
    {
        double s = 0;
        foreach (var k in keys)
        {
            if (k <= start + 0.001) s = k;
            else break;
        }
        var e = duration > 0 ? duration : end;
        foreach (var k in keys)
        {
            if (k >= end - 0.001) { e = k; break; }
        }
        return (s, Math.Max(e, s));
    }
}

/// <summary>Точный кадр видео в заданный момент (JPEG) для предпросмотра, для любого кодека.</summary>
public static class FrameGrabber
{
    public static async Task<byte[]?> GrabJpegAsync(string ffmpeg, string input, double seconds, int maxWidth, CancellationToken ct)
    {
        var args = new[]
        {
            "-hide_banner", "-nostdin", "-v", "error", "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", input, "-frames:v", "1", "-vf", $"scale='min(iw,{maxWidth})':-2", "-q:v", "3",
            "-f", "image2pipe", "-c:v", "mjpeg", "-",
        };
        using var p = Process.Start(ProcessUtil.CreateStartInfo(ffmpeg, args));
        if (p == null) return null;
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        var err = p.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms, CancellationToken.None);
        await p.WaitForExitAsync(CancellationToken.None);
        await err;
        ct.ThrowIfCancellationRequested();
        return p.ExitCode == 0 && ms.Length > 0 ? ms.ToArray() : null;
    }
}
