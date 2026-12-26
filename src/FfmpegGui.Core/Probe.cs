using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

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
        List<string>? audioTags = null;
        Dictionary<string, string>? audioValues = null;
        Dictionary<string, string>? globalValues = null;
        foreach (var s in streams.EnumerateArray())
        {
            var type = Str(s, "codec_type");
            if (type == "video" && !haveVideo && !IsCover(s)) { video = s; haveVideo = true; }
            else if (type == "audio" && !hasAudio) { hasAudio = true; audioTags = TagKeys(s); audioValues = TagMap(s); }
        }
        if (!haveVideo) return null;

        double duration = 0;
        long size = 0;
        long formatBitrate = 0;
        List<string>? globalTags = null;
        DateTime? creation = null;
        double? lat = null, lon = null;
        if (root.TryGetProperty("format", out var fmt))
        {
            globalTags = TagKeys(fmt);
            globalValues = TagMap(fmt);
            if (fmt.TryGetProperty("tags", out var ftags) && ftags.ValueKind == JsonValueKind.Object)
            {
                foreach (var t in ftags.EnumerateObject())
                {
                    var key = t.Name.ToLowerInvariant();
                    var val = t.Value.ValueKind == JsonValueKind.String ? t.Value.GetString() ?? "" : "";
                    if (key == "creation_time") creation = ParseTime(val);
                    else if (lat == null && (key.Contains("location") || key.Contains("iso6709")))
                    {
                        var m = Regex.Match(val, @"^\s*([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)");
                        if (m.Success)
                        {
                            lat = Dbl(m.Groups[1].Value);
                            lon = Dbl(m.Groups[2].Value);
                        }
                    }
                }
            }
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

        if (creation == null && video.TryGetProperty("tags", out var vt)) creation = ParseTime(Str(vt, "creation_time"));

        return new MediaInfo(file, duration, width, height, rotation, fps,
            Str(video, "codec_name"), Str(video, "pix_fmt"), vbr, hasAudio, size,
            creation, lat, lon, globalTags, TagKeys(video), audioTags, globalValues, TagMap(video), audioValues);
    }

    static Dictionary<string, string> TagMap(JsonElement e)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object)
            foreach (var p in t.EnumerateObject()) d[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
        return d;
    }

    static List<string> TagKeys(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object
            ? t.EnumerateObject().Select(p => p.Name).ToList()
            : new List<string>();

    static DateTime? ParseTime(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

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
