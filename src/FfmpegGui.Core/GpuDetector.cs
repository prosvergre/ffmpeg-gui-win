namespace FfmpegGui.Core;

public static class GpuDetector
{
    /// <summary>Пробным кодированием проверяет, работают ли NVENC-кодеры (наличие в ffmpeg + видеокарта + драйвер).</summary>
    public static async Task<GpuInfo> DetectAsync(string ffmpeg, CancellationToken ct = default)
    {
        var (h264, e1) = await TryAsync(ffmpeg, "h264_nvenc", ct);
        var (hevc, e2) = await TryAsync(ffmpeg, "hevc_nvenc", ct);
        if (h264 || hevc) return new GpuInfo(h264, hevc, "NVIDIA NVENC");
        var err = string.IsNullOrWhiteSpace(e1) ? e2 : e1;
        return GpuInfo.None(Shorten(err), $"h264_nvenc:\n{e1}\nhevc_nvenc:\n{e2}");
    }

    static async Task<(bool Ok, string Err)> TryAsync(string ffmpeg, string encoder, CancellationToken ct)
    {
        var args = new[]
        {
            "-hide_banner", "-v", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:r=25:d=0.2",
            "-c:v", encoder, "-f", "null", "-",
        };
        try
        {
            var (code, _, err) = await ProcessUtil.RunAsync(ffmpeg, args, TimeSpan.FromSeconds(20), ct);
            return (code == 0, err);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    static string Shorten(string s)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var key = lines.Where(l =>
            l.Contains("Driver does not support", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("minimum required", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("No NVENC capable", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("Cannot load", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("Unknown encoder", StringComparison.OrdinalIgnoreCase)).ToList();
        var text = key.Count > 0
            ? string.Join(" ", key.Select(l => l.Contains(']') ? l[(l.IndexOf(']') + 1)..].Trim() : l))
            : lines.LastOrDefault() ?? "неизвестная причина";
        return text.Length > 220 ? text[..220] + "…" : text;
    }
}
