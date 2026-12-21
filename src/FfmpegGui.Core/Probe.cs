using System.Globalization;
using System.Text.Json;

namespace FfmpegGui.Core;

public static class Probe
{
    public static async Task<MediaInfo?> RunAsync(string ffprobe, string file, CancellationToken ct = default)
    {
        var args = new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file };
        var (code, stdout, _) = await ProcessUtil.RunAsync(ffprobe, args, TimeSpan.FromSeconds(30), ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout)) return null;

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        if (!root.TryGetProperty("streams", out var streams)) return null;

        JsonElement video = default;
        var haveVideo = false;
        var hasAudio = false;
        foreach (var s in streams.EnumerateArray())
        {
            var type = Str(s, "codec_type");
            if (type == "video" && !haveVideo && !IsCover(s)) { video = s; haveVideo = true; }
            else if (type == "audio") hasAudio = true;
        }
        if (!haveVideo) return null;

        double duration = 0;
        long size = 0;
        long formatBitrate = 0;
        if (root.TryGetProperty("format", out var fmt))
        {
            duration = Dbl(Str(fmt, "duration"));
            long.TryParse(Str(fmt, "size"), out size);
            long.TryParse(Str(fmt, "bit_rate"), out formatBitrate);
        }
        if (duration <= 0) duration = Dbl(Str(video, "duration"));
        if (size == 0) { try { size = new FileInfo(file).Length; } catch { } }

        var width = video.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
        var height = video.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
        var fps = Fraction(Str(video, "avg_frame_rate"));
        if (fps <= 0) fps = Fraction(Str(video, "r_frame_rate"));
        long vbr = 0;
        long.TryParse(Str(video, "bit_rate"), out vbr);
        if (vbr == 0) vbr = formatBitrate;

        var rotation = 0;
        if (video.TryGetProperty("side_data_list", out var sd))
        {
            foreach (var d in sd.EnumerateArray())
                if (d.TryGetProperty("rotation", out var r) && r.ValueKind == JsonValueKind.Number)
                    rotation = (int)Math.Round(r.GetDouble());
        }
        else if (video.TryGetProperty("tags", out var tags) && int.TryParse(Str(tags, "rotate"), out var rot))
        {
            rotation = rot;
        }

        return new MediaInfo(file, duration, width, height, rotation, fps,
            Str(video, "codec_name"), Str(video, "pix_fmt"), vbr, hasAudio, size);
    }

    static bool IsCover(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var d) &&
        d.TryGetProperty("attached_pic", out var a) && a.ValueKind == JsonValueKind.Number && a.GetInt32() == 1;

    static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
            : "";

    static double Dbl(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

    static double Fraction(string s)
    {
        var parts = s.Split('/');
        if (parts.Length == 2 && Dbl(parts[0]) > 0 && Dbl(parts[1]) > 0) return Dbl(parts[0]) / Dbl(parts[1]);
        return Dbl(s);
    }
}
