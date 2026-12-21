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
        return GpuInfo.None(Shorten(err));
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
        var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "неизвестная причина";
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
