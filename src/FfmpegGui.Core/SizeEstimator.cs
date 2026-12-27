namespace FfmpegGui.Core;

/// <summary>Оценка размера результата по пробным фрагментам (кодируем 2–3 коротких куска теми же настройками).</summary>
public static class SizeEstimator
{
    public static async Task<string> TextAsync(FfmpegPaths ff, MediaInfo info, EncodeSettings s, GpuInfo gpu, CancellationToken ct)
    {
        if (s.Operation != Operation.Compress) return "≈ как у оригинала (без перекодирования)";
        var gpuOk = s.Codec == VideoCodec.H264 ? gpu.H264 : gpu.Hevc;
        var engines = new List<Engine>();
        if (s.Mode != EncodeMode.Gpu) engines.Add(Engine.Cpu);
        if (s.Mode != EncodeMode.Cpu && gpuOk) engines.Add(Engine.Gpu);
        if (engines.Count == 0) return "GPU недоступен";

        var parts = new List<string>();
        foreach (var e in engines)
        {
            var r = await EstimateAsync(ff, info, s, e, ct);
            if (r == null) { parts.Add("не удалось оценить"); continue; }
            var t = Format.EstimateRange(r.Value.Low, r.Value.Mid, r.Value.High);
            parts.Add(engines.Count > 1 ? $"{(e == Engine.Gpu ? "GPU" : "CPU")} {t}" : t);
        }
        return string.Join("; ", parts);
    }

    public static async Task<(double Low, double Mid, double High)?> EstimateAsync(
        FfmpegPaths ff, MediaInfo info, EncodeSettings s, Engine engine, CancellationToken ct)
    {
        var dur = info.DurationSec;
        if (dur <= 0) return null;
        var n = dur < 15 ? 2 : 3;
        var len = Math.Min(5.0, dur / (n + 1));
        if (len < 0.5) return null;

        var rates = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var start = Math.Max(0, dur * (i + 1) / (n + 1) - len / 2);
            var tmp = Path.Combine(Path.GetTempPath(), $"ffg-est-{Guid.NewGuid():N}.tmp");
            try
            {
                var args = CommandBuilder.Build(info.Path, tmp, info, s, engine);
                var iIdx = args.IndexOf("-i");
                args.Insert(iIdx, FormatSec(start));
                args.Insert(iIdx, "-ss");
                var mIdx = args.IndexOf("-movflags");
                args.Insert(mIdx, FormatSec(len));
                args.Insert(mIdx, "-t");
                var (code, _, _) = await ProcessUtil.RunAsync(ff.Ffmpeg, args, TimeSpan.FromMinutes(10), ct);
                if (code == 0 && File.Exists(tmp))
                {
                    var bytes = new FileInfo(tmp).Length;
                    if (bytes > 0) rates.Add(bytes / len);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        if (rates.Count == 0) return null;

        var mean = rates.Average() * dur;
        // диапазон по разбросу фрагментов, но не уже ±15% (фрагментов мало, начало каждого содержит ключевой кадр)
        var low = Math.Min(mean * 0.85, rates.Min() * dur);
        var high = Math.Max(mean * 1.15, rates.Max() * dur);
        return (low, mean, high);
    }

    static string FormatSec(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
