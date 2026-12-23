using System.Globalization;
using System.Text.Json;

namespace FfmpegGui.Core;

/// <summary>Аудиофильтры для режима «Только громкость».</summary>
public static class AudioFilters
{
    const string Target = "I=-16:TP=-1.5:LRA=11";

    public static async Task<string> BuildAsync(string ffmpeg, MediaInfo info, EncodeSettings s, CancellationToken ct)
    {
        switch (s.VolumeMode)
        {
            case VolumeMode.DynNorm:
                return "dynaudnorm";
            case VolumeMode.LoudNorm:
                var m = await MeasureAsync(ffmpeg, info.Path, ct);
                var f = m == null
                    ? $"loudnorm={Target}" // одиночный проход, если измерение не удалось
                    : $"loudnorm={Target}:measured_I={m[0]}:measured_TP={m[1]}:measured_LRA={m[2]}:measured_thresh={m[3]}:offset={m[4]}:linear=true";
                return f + ",aresample=48000"; // loudnorm внутри работает на 192 кГц — возвращаем нормальную частоту
            default:
                var g = s.VolumePercent / 100.0;
                var vol = "volume=" + g.ToString("0.###", CultureInfo.InvariantCulture);
                if (g > 1.0) vol += ",alimiter=limit=0.97:level=0"; // защита от клиппинга при усилении
                return vol;
        }
    }

    /// <summary>Первый проход loudnorm: измеряет громкость. Возвращает [input_i, input_tp, input_lra, input_thresh, target_offset] или null.</summary>
    static async Task<string[]?> MeasureAsync(string ffmpeg, string input, CancellationToken ct)
    {
        try
        {
            var args = new[]
            {
                "-hide_banner", "-nostdin", "-nostats", "-i", input, "-map", "0:a:0",
                "-af", $"loudnorm={Target}:print_format=json", "-vn", "-f", "null", "-",
            };
            var (code, _, err) = await ProcessUtil.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(15), ct);
            if (code != 0) return null;
            var i = err.LastIndexOf('{');
            var j = err.LastIndexOf('}');
            if (i < 0 || j < i) return null;
            using var doc = JsonDocument.Parse(err[i..(j + 1)]);
            var keys = new[] { "input_i", "input_tp", "input_lra", "input_thresh", "target_offset" };
            var res = new string[keys.Length];
            for (var k = 0; k < keys.Length; k++)
            {
                var v = doc.RootElement.GetProperty(keys[k]).GetString() ?? "";
                if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || double.IsInfinity(d) || double.IsNaN(d)) return null;
                res[k] = v;
            }
            return res;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}
