namespace FfmpegGui.Core;

public static class CommandBuilder
{
    /// <summary>Собирает аргументы ffmpeg (без shell — список аргументов, кавычки не нужны).</summary>
    public static List<string> Build(string input, string output, MediaInfo info, EncodeSettings s, Engine engine)
    {
        var a = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-progress", "pipe:1", "-nostats", "-y",
            "-i", input, "-map", "0:v:0", "-map", "0:a?",
        };
        var q = s.Quality.ToString();

        // Видеофильтры. Поворот по display matrix ffmpeg применяет сам перед этой цепочкой.
        var vf = new List<string>();
        if (s.MaxShortSide > 0)
        {
            var n = s.MaxShortSide;
            vf.Add($"scale='if(gt(iw,ih),-2,min(iw,{n}))':'if(gt(iw,ih),min(ih,{n}),-2)'");
        }
        if (s.MaxFps > 0 && info.Fps > s.MaxFps + 0.5)
            vf.Add($"fps={s.MaxFps}");
        vf.Add("crop=trunc(iw/2)*2:trunc(ih/2)*2"); // чётные размеры для yuv420p/NVENC (без чёрных полос)
        a.AddRange(new[] { "-vf", string.Join(",", vf) });

        if (engine == Engine.Cpu)
        {
            if (s.Codec == VideoCodec.H264)
                a.AddRange(new[] { "-c:v", "libx264", "-preset", s.CpuPreset, "-crf", q });
            else
                a.AddRange(new[] { "-c:v", "libx265", "-preset", s.CpuPreset, "-crf", q, "-tag:v", "hvc1", "-x265-params", "log-level=error" });
        }
        else
        {
            var enc = s.Codec == VideoCodec.H264 ? "h264_nvenc" : "hevc_nvenc";
            a.AddRange(new[]
            {
                "-c:v", enc, "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", s.GpuQuality.ToString(), "-b:v", "0",
                "-spatial-aq", "1", "-rc-lookahead", "20",
            });
            if (s.Codec == VideoCodec.Hevc) a.AddRange(new[] { "-tag:v", "hvc1" });
        }
        a.AddRange(new[] { "-pix_fmt", "yuv420p" });

        switch (s.Audio)
        {
            case AudioMode.None: a.Add("-an"); break;
            case AudioMode.Copy: a.AddRange(new[] { "-c:a", "copy" }); break;
            default: a.AddRange(new[] { "-c:a", "aac", "-b:a", $"{s.AudioKbps}k" }); break;
        }

        if (s.StripMetadata) a.AddRange(new[] { "-map_metadata", "-1", "-map_chapters", "-1" });
        else a.AddRange(new[] { "-map_metadata", "0" });

        a.AddRange(new[] { "-movflags", "+faststart", "-f", "mp4", output });
        return a;
    }
}
