using System.Globalization;
using System.Text.Json;

namespace FfmpegGui.Core;

/// <summary>Формирование итогового имени: дата, координаты, место, разрешение, кодек, битрейт, параметры.</summary>
public static class OutputNaming
{
    static readonly HttpClient Http = CreateHttp();
    static readonly Dictionary<string, string?> GeoCache = new();
    static readonly SemaphoreSlim GeoLock = new(1, 1);
    static DateTime _lastGeoRequest = DateTime.MinValue;

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("ffmpeg-gui-win/0.2 (+https://github.com/prosvergre/ffmpeg-gui-win)");
        return h;
    }

    public static string OutputDir(string input, EncodeSettings s)
    {
        var dir = s.SaveBesideOriginal || string.IsNullOrWhiteSpace(s.OutputFolder)
            ? Path.GetDirectoryName(input)!
            : s.OutputFolder;
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Контейнер результата: при сжатии всегда mp4, в режимах без перекодирования — как у оригинала.</summary>
    public static (string Format, string Ext) Container(string input, EncodeSettings s)
    {
        if (s.Operation is Operation.Compress or Operation.CutEncode) return ("mp4", ".mp4");
        return Path.GetExtension(input).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => ("mp4", ".mp4"),
            ".mov" => ("mov", ".mov"),
            ".3gp" => ("3gp", ".3gp"),
            ".webm" => ("webm", ".webm"),
            ".avi" => ("avi", ".avi"),
            ".ts" or ".mts" or ".m2ts" => ("mpegts", ".ts"),
            _ => ("matroska", ".mkv"),
        };
    }

    public static string PartPath(string input, EncodeSettings s) =>
        Path.Combine(OutputDir(input, s), Path.GetFileNameWithoutExtension(input) + "." + Guid.NewGuid().ToString("N")[..8] + ".part");

    /// <summary>Название места по координатам (OpenStreetMap Nominatim). Только если включено и в видео есть координаты.</summary>
    public static async Task<string?> ResolveGeoAsync(MediaInfo info, EncodeSettings s, CancellationToken ct)
    {
        if (!s.NameGeo || info.Latitude is not { } lat || info.Longitude is not { } lon) return null;
        var key = FormattableString.Invariant($"{lat:0.000},{lon:0.000}");
        await GeoLock.WaitAsync(ct);
        try
        {
            if (GeoCache.TryGetValue(key, out var cached)) return cached;
            var wait = _lastGeoRequest.AddSeconds(1.1) - DateTime.UtcNow; // правила Nominatim: не чаще 1 запроса в секунду
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);

            string? result = null;
            try
            {
                var url = FormattableString.Invariant(
                    $"https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=10&accept-language=ru&lat={lat:0.#####}&lon={lon:0.#####}");
                var json = await Http.GetStringAsync(url, ct);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("address", out var addr))
                {
                    string? place = null;
                    foreach (var k in new[] { "city", "town", "village", "hamlet", "suburb", "municipality", "county", "state" })
                    {
                        if (addr.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String) { place = v.GetString(); break; }
                    }
                    var country = addr.TryGetProperty("country", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    var joined = string.Join("-", new[] { place, country }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    result = joined.Length > 0 ? joined : null;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { result = null; }

            _lastGeoRequest = DateTime.UtcNow;
            GeoCache[key] = result;
            return result;
        }
        finally
        {
            GeoLock.Release();
        }
    }

    static (int W, int H) OutSize(MediaInfo info, EncodeSettings s)
    {
        int w = info.DisplayWidth, h = info.DisplayHeight;
        var shortSide = Math.Min(w, h);
        if ((s.Operation is Operation.Compress or Operation.CutEncode) && s.MaxShortSide > 0 && shortSide > s.MaxShortSide)
        {
            var k = (double)s.MaxShortSide / shortSide;
            w = (int)Math.Round(w * k);
            h = (int)Math.Round(h * k);
        }
        return (w & ~1, h & ~1);
    }

    static string ParamsToken(EncodeSettings s, Engine engine)
    {
        if (s.Operation == Operation.StripOnly) return "meta";
        if (s.Operation == Operation.Cut) return "cut";
        if (s.Operation == Operation.Volume)
            return s.VolumeMode switch { VolumeMode.LoudNorm => "loudnorm", VolumeMode.DynNorm => "dynaudnorm", _ => $"vol{s.VolumePercent}" };
        var q = engine == Engine.Gpu ? s.GpuQuality : s.Quality;
        var t = $"{(engine == Engine.Gpu ? "gpu" : "cpu")}-q{q}";
        t += s.Denoise switch { DenoiseLevel.Light => "-dnl", DenoiseLevel.Medium => "-dnm", DenoiseLevel.Strong => "-dns", _ => "" };
        return t;
    }

    static string Sanitize(string text)
    {
        var bad = Path.GetInvalidFileNameChars();
        var chars = text.Select(c => bad.Contains(c) || c == ' ' ? '-' : c).ToArray();
        return new string(chars);
    }

    public static string FinalPath(string input, MediaInfo info, EncodeSettings s, Engine engine, long outSize, string? geo, string? clipTag = null)
    {
        var parts = new List<string>();
        if (clipTag != null) parts.Add(clipTag);
        if (s.NameDate)
        {
            var t = info.CreationUtc?.ToLocalTime() ?? File.GetLastWriteTime(input);
            parts.Add(t.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture));
        }
        if (s.NameCoords && info.Latitude is { } la && info.Longitude is { } lo)
            parts.Add(FormattableString.Invariant($"{Math.Abs(la):0.####}{(la >= 0 ? 'N' : 'S')}-{Math.Abs(lo):0.####}{(lo >= 0 ? 'E' : 'W')}"));
        if (s.NameGeo && !string.IsNullOrWhiteSpace(geo)) parts.Add(geo);
        if (s.NameResolution)
        {
            var (w, h) = OutSize(info, s);
            parts.Add($"{w}x{h}");
        }
        if (s.NameCodec)
        {
            var codec = s.Operation is Operation.Compress or Operation.CutEncode
                ? (s.Codec == VideoCodec.H264 ? "h264" : "h265")
                : (info.CodecName.Equals("hevc", StringComparison.OrdinalIgnoreCase) ? "h265" : info.CodecName.ToLowerInvariant());
            parts.Add(codec);
        }
        if (s.NameBitrate && info.DurationSec > 0)
            parts.Add(FormattableString.Invariant($"{outSize * 8.0 / info.DurationSec / 1e6:0.#}Mbps"));
        if (s.NameParams) parts.Add(ParamsToken(s, engine));

        var name = Path.GetFileNameWithoutExtension(input);
        if (parts.Count > 0) name += "_" + string.Join("_", parts.Select(Sanitize));
        var suffix = s.Operation switch { Operation.StripOnly => "_meta", Operation.Volume => "_vol", Operation.Cut => "_cut", _ => s.Suffix };
        name = Sanitize(name + suffix);
        if (name.Length > 200) name = name[..200];

        var dir = OutputDir(input, s);
        var ext = Container(input, s).Ext;
        var path = Path.Combine(dir, name + ext);
        var i = 2;
        while (File.Exists(path)) path = Path.Combine(dir, $"{name} ({i++}){ext}");
        return path;
    }

    /// <summary>Переименовывает временный файл в итоговый и выставляет даты (оригинал + 1 секунда).</summary>
    public static string Finalize(string partPath, MediaInfo info, EncodeSettings s, Engine engine, long outSize, string? geo, string? clipTag = null)
    {
        var final = FinalPath(info.Path, info, s, engine, outSize, geo, clipTag);
        File.Move(partPath, final, false);
        if (s.ShiftFileTimes)
        {
            try
            {
                var one = TimeSpan.FromSeconds(1);
                var created = File.GetCreationTimeUtc(info.Path) + one;
                var written = File.GetLastWriteTimeUtc(info.Path) + one;
                File.SetCreationTimeUtc(final, created);
                File.SetLastWriteTimeUtc(final, written);
                File.SetLastAccessTimeUtc(final, written);
            }
            catch { }
        }
        return final;
    }
}
