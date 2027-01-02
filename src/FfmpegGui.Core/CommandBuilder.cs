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

        // Видеофильтры. Поворот по display matrix ffmpeg применяет сам перед этой цепочкой.
        var vf = new List<string>();
        var dn = s.Denoise switch
        {
            DenoiseLevel.Light => "hqdn3d=2:1.5:3:2.25",
            DenoiseLevel.Medium => "hqdn3d=4:3:6:4.5",
            DenoiseLevel.Strong => "hqdn3d=7:5:11:8",
            _ => null,
        };
        if (dn != null) vf.Add(dn); // шумоподавление на полном разрешении, до масштабирования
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
            var q = s.Quality.ToString();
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

        AddMetadata(a, info, s);

        a.AddRange(new[] { "-movflags", "+faststart", "-f", "mp4", output });
        return a;
    }

    /// <summary>Режимы без перекодирования видео: «только удалить данные» (audioFilter == null) и «только громкость».</summary>
    public static List<string> BuildCopy(string input, string output, MediaInfo info, EncodeSettings s, string container, string? audioFilter)
    {
        var a = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-progress", "pipe:1", "-nostats", "-y",
            "-i", input, "-map", "0:v:0", "-map", "0:a?", "-c:v", "copy",
        };
        if (audioFilter == null)
        {
            a.AddRange(new[] { "-c:a", "copy" });
        }
        else
        {
            a.AddRange(new[] { "-af", audioFilter });
            if (container == "webm") a.AddRange(new[] { "-c:a", "libopus", "-b:a", "160k" });
            else a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        }
        AddMetadata(a, info, s);
        if (container is "mp4" or "mov" or "3gp") a.AddRange(new[] { "-movflags", "+faststart" });
        a.AddRange(new[] { "-f", container, output });
        return a;
    }

    /// <summary>Вырезает интервал: -ss перед входом (быстрый и точный поиск), -t перед форматом вывода.</summary>
    public static void InsertRange(List<string> a, double start, double duration, bool copyStreams)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var i = a.IndexOf("-i");
        a.Insert(i, start.ToString("0.###", inv));
        a.Insert(i, "-ss");
        var f = a.LastIndexOf("-f");
        if (copyStreams)
        {
            a.Insert(f, "make_zero");
            a.Insert(f, "-avoid_negative_ts");
            f = a.LastIndexOf("-f");
        }
        a.Insert(f, duration.ToString("0.###", inv));
        a.Insert(f, "-t");
    }

    static void AddMetadata(List<string> a, MediaInfo info, EncodeSettings s)
    {
        var skip = s.Meta.OverriddenKeys();
        if (!s.StripEnabled)
        {
            a.AddRange(new[] { "-map_metadata", "0" });
        }
        else
        {
            var all = s.StripLocation && s.StripDates && s.StripDevice && s.StripOther && s.StripStreamTags;
            if (all)
            {
                a.AddRange(new[] { "-map_metadata", "-1" });
            }
            else
            {
                a.AddRange(new[] { "-map_metadata", "0" });
                RemoveKeys(a, "-metadata", info.GlobalTags, s, false, skip);
            }
            RemoveKeys(a, "-metadata:s:v:0", info.VideoTags, s, true, skip);
            RemoveKeys(a, "-metadata:s:a:0", info.AudioTags, s, true, skip);

            if (s.StripChapters) a.AddRange(new[] { "-map_chapters", "-1" });
            // без bitexact muxer подставит тег encoder=Lavf… и «текущую» дату создания
            if (s.StripDates || s.StripDevice) a.AddRange(new[] { "-fflags", "+bitexact" });
        }
        AddEdits(a, info, s.Meta);
    }

    /// <summary>Записывает правки метаданных. Подстановки {name} и {date} вычисляются для каждого файла отдельно.</summary>
    static void AddEdits(List<string> a, MediaInfo info, MetadataEdits m)
    {
        void Tag(string option, string key, string value)
        {
            a.Add(option);
            a.Add(key + "=" + value);
        }
        void Text(string key, TagEdit e)
        {
            if (e.Mode == FieldMode.Set) Tag("-metadata", key, MetadataEdits.ExpandTokens(e.Value, info));
            else if (e.Mode == FieldMode.Clear) Tag("-metadata", key, "");
        }

        Text("title", m.Title);
        Text("artist", m.Artist);
        Text("comment", m.Comment);
        Text("description", m.Description);
        Text("copyright", m.Copyright);

        if (m.ResolveDateUtc(info) is { } utc)
        {
            var iso = utc.ToString("yyyy-MM-dd'T'HH:mm:ss'.000000Z'", System.Globalization.CultureInfo.InvariantCulture);
            Tag("-metadata", "creation_time", iso);
            Tag("-metadata", "date", utc.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            Tag("-metadata:s:v:0", "creation_time", iso);
            if (info.HasAudio) Tag("-metadata:s:a:0", "creation_time", iso);
        }

        var hasEng = info.GlobalTags?.Contains("location-eng", StringComparer.OrdinalIgnoreCase) == true;
        var lmode = m.LocationMode;
        var lat = m.Latitude;
        var lon = m.Longitude;
        if (m.PerFile.TryGetValue(info.Path, out var own)) // индивидуальные координаты перекрывают общие
        {
            lmode = own.Mode;
            lat = own.Latitude;
            lon = own.Longitude;
        }
        if (lmode == FieldMode.Set)
        {
            var v = GeoParser.Iso6709(lat, lon);
            Tag("-metadata", "location", v);
            if (hasEng) Tag("-metadata", "location-eng", v);
        }
        else if (lmode == FieldMode.Clear)
        {
            Tag("-metadata", "location", "");
            if (hasEng) Tag("-metadata", "location-eng", "");
        }
    }

    static bool Selected(TagCategory c, EncodeSettings s, bool streamLevel) => c switch
    {
        TagCategory.Location => s.StripLocation,
        TagCategory.Date => s.StripDates,
        TagCategory.Device => s.StripDevice,
        TagCategory.Other => streamLevel ? s.StripStreamTags : s.StripOther,
        _ => false,
    };

    static void RemoveKeys(List<string> a, string option, IReadOnlyList<string>? keys, EncodeSettings s, bool streamLevel, HashSet<string> skip)
    {
        if (keys == null) return;
        foreach (var k in keys)
        {
            if (skip.Contains(k)) continue;
            if (!Selected(MetadataTags.Classify(k), s, streamLevel)) continue;
            a.Add(option);
            a.Add(k + "="); // пустое значение удаляет тег
        }
    }
}
