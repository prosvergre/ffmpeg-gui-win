using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FfmpegGui.Core;

public enum FieldMode { Keep, Set, Clear }
public enum DateMode { Keep, Set, Shift, FromFile }

public sealed class TagEdit
{
    public FieldMode Mode { get; set; } = FieldMode.Keep;
    public string Value { get; set; } = "";
    public TagEdit Clone() => (TagEdit)MemberwiseClone();
}

/// <summary>Индивидуальные координаты одного файла (перекрывают общие).</summary>
public sealed class PerFileLocation
{
    public FieldMode Mode { get; set; } = FieldMode.Set; // Set или Clear
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

/// <summary>Правки метаданных, которые применяются ко всем файлам очереди.</summary>
public sealed class MetadataEdits
{
    public TagEdit Title { get; set; } = new();
    public TagEdit Artist { get; set; } = new();
    public TagEdit Comment { get; set; } = new();
    public TagEdit Description { get; set; } = new();
    public TagEdit Copyright { get; set; } = new();

    public DateMode DateMode { get; set; } = DateMode.Keep;
    /// <summary>Для DateMode.Set: время по часам компьютера.</summary>
    public DateTime DateLocal { get; set; } = DateTime.Today;
    /// <summary>Для DateMode.Shift: сдвиг в минутах (может быть отрицательным).</summary>
    public int ShiftMinutes { get; set; }

    public FieldMode LocationMode { get; set; } = FieldMode.Keep;
    public double Latitude { get; set; }
    public double Longitude { get; set; }

    /// <summary>Свои координаты у отдельных файлов (по полному пути). Не сохраняется в настройках и профилях.</summary>
    [JsonIgnore]
    public Dictionary<string, PerFileLocation> PerFile { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsEmpty =>
        Title.Mode == FieldMode.Keep && Artist.Mode == FieldMode.Keep && Comment.Mode == FieldMode.Keep &&
        Description.Mode == FieldMode.Keep && Copyright.Mode == FieldMode.Keep &&
        DateMode == DateMode.Keep && LocationMode == FieldMode.Keep && PerFile.Count == 0;

    public MetadataEdits Clone()
    {
        var c = (MetadataEdits)MemberwiseClone();
        c.Title = Title.Clone();
        c.Artist = Artist.Clone();
        c.Comment = Comment.Clone();
        c.Description = Description.Clone();
        c.Copyright = Copyright.Clone();
        c.PerFile = new Dictionary<string, PerFileLocation>(PerFile, StringComparer.OrdinalIgnoreCase);
        return c;
    }

    public string Summary()
    {
        var parts = new List<string>();
        void T(string label, TagEdit e)
        {
            if (e.Mode != FieldMode.Keep) parts.Add(label + (e.Mode == FieldMode.Clear ? " (очистить)" : ""));
        }
        T("название", Title); T("автор", Artist); T("комментарий", Comment);
        T("описание", Description); T("авторские права", Copyright);
        if (DateMode != DateMode.Keep)
            parts.Add(DateMode switch { DateMode.Set => "дата", DateMode.Shift => "сдвиг даты", _ => "дата из файла" });
        if (LocationMode == FieldMode.Set) parts.Add("координаты");
        else if (LocationMode == FieldMode.Clear) parts.Add("координаты (удалить)");
        if (PerFile.Count > 0) parts.Add($"свои координаты у {PerFile.Count} файл(ов)");
        return string.Join(", ", parts);
    }

    /// <summary>Ключи тегов, которые заданы правками (их не нужно удалять отдельно).</summary>
    public HashSet<string> OverriddenKeys()
    {
        var h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Title.Mode != FieldMode.Keep) h.Add("title");
        if (Artist.Mode != FieldMode.Keep) h.Add("artist");
        if (Comment.Mode != FieldMode.Keep) h.Add("comment");
        if (Description.Mode != FieldMode.Keep) h.Add("description");
        if (Copyright.Mode != FieldMode.Keep) h.Add("copyright");
        if (DateMode != DateMode.Keep) { h.Add("creation_time"); h.Add("date"); }
        if (LocationMode != FieldMode.Keep || PerFile.Count > 0) { h.Add("location"); h.Add("location-eng"); }
        return h;
    }

    /// <summary>Подстановки в тексте: {name} — имя файла, {date} — дата съёмки (гггг-мм-дд).</summary>
    public static string ExpandTokens(string text, MediaInfo info)
    {
        if (!text.Contains('{')) return text;
        var date = (info.CreationUtc?.ToLocalTime() ?? File.GetLastWriteTime(info.Path)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return text.Replace("{name}", Path.GetFileNameWithoutExtension(info.Path)).Replace("{date}", date);
    }

    /// <summary>Итоговая дата создания (UTC) для конкретного файла или null, если дату менять не надо.</summary>
    public DateTime? ResolveDateUtc(MediaInfo info) => DateMode switch
    {
        DateMode.Set => DateTime.SpecifyKind(DateLocal, DateTimeKind.Local).ToUniversalTime(),
        DateMode.Shift => (info.CreationUtc ?? File.GetLastWriteTimeUtc(info.Path)).AddMinutes(ShiftMinutes),
        DateMode.FromFile => File.GetLastWriteTimeUtc(info.Path),
        _ => null,
    };

    /// <summary>Сдвиг времени: «+3:00», «-0:30», «+3h», «-90m», просто «3» (часы).</summary>
    public static bool TryParseShift(string? text, out int minutes)
    {
        minutes = 0;
        var t = (text ?? "").Trim().Replace(" ", "");
        var m = Regex.Match(t, @"^([+-]?)(\d+):(\d{1,2})$");
        if (m.Success)
        {
            var v = int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
            minutes = m.Groups[1].Value == "-" ? -v : v;
            return true;
        }
        m = Regex.Match(t, @"^([+-]?)(\d+)(m|min|м|мин)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var v = int.Parse(m.Groups[2].Value);
            minutes = m.Groups[1].Value == "-" ? -v : v;
            return true;
        }
        m = Regex.Match(t, @"^([+-]?)(\d+)(h|ч)?$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var v = int.Parse(m.Groups[2].Value) * 60;
            minutes = m.Groups[1].Value == "-" ? -v : v;
            return true;
        }
        return false;
    }

    public static string FormatShift(int minutes) =>
        $"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60}:{Math.Abs(minutes) % 60:00}";
}

/// <summary>Разбор координат: ссылки OpenStreetMap и Google Maps, «lat, lon», ISO 6709, «40.99N 69.36E».</summary>
public static class GeoParser
{
    const string Num = @"-?\d+(?:\.\d+)?";

    public static bool TryParseNumber(string? s, out double value) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    public static string Iso6709(double lat, double lon) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{(lat < 0 ? '-' : '+')}{Math.Abs(lat):00.0000}{(lon < 0 ? '-' : '+')}{Math.Abs(lon):000.0000}/");

    public static bool Validate(double lat, double lon, out string error)
    {
        error = "";
        if (lat < -90 || lat > 90)
        {
            error = "Широта должна быть от −90 до 90" + (Math.Abs(lon) <= 90 ? " (возможно, перепутаны широта и долгота)" : "");
            return false;
        }
        if (lon < -180 || lon > 180) { error = "Долгота должна быть от −180 до 180"; return false; }
        return true;
    }

    public static bool TryParse(string? input, out double lat, out double lon, out string error) =>
        TryParse(input, out lat, out lon, out error, out _);

    /// <summary>
    /// В ссылках карт обычно два набора координат: центр карты (куда пользователь сдвинул карту) и маркер (старое место).
    /// Новым считаем центр карты; note поясняет, что именно взято.
    /// </summary>
    public static bool TryParse(string? input, out double lat, out double lon, out string error, out string note)
    {
        lat = lon = 0;
        error = "";
        note = "";
        var s = (input ?? "").Trim();
        if (s.Length == 0) { error = "Пусто"; return false; }
        try { s = Uri.UnescapeDataString(s); } catch { }

        // OpenStreetMap: #map=zoom/центр_широта/центр_долгота и ?mlat=&mlon= (маркер)
        var osmCenter = Regex.Match(s, $@"#map=\d+(?:\.\d+)?/({Num})/({Num})");
        var osmMarker = Regex.Match(s, $@"[?&]mlat=({Num})&(?:amp;)?mlon=({Num})");
        if (osmCenter.Success)
        {
            note = "центр карты" + OtherNote(osmMarker, osmCenter, "маркер");
            return Finish(osmCenter.Groups[1].Value, osmCenter.Groups[2].Value, 1, 1, out lat, out lon, out error);
        }
        if (osmMarker.Success)
        {
            note = "маркер";
            return Finish(osmMarker.Groups[1].Value, osmMarker.Groups[2].Value, 1, 1, out lat, out lon, out error);
        }

        // Google Maps: @широта,долгота,zoom — центр карты; !3d…!4d… — метка места
        var gCenter = Regex.Match(s, $@"@({Num}),({Num})");
        var gPlace = Regex.Match(s, $@"!3d({Num})!4d({Num})");
        if (gCenter.Success)
        {
            note = "центр карты" + OtherNote(gPlace, gCenter, "метка");
            return Finish(gCenter.Groups[1].Value, gCenter.Groups[2].Value, 1, 1, out lat, out lon, out error);
        }
        if (gPlace.Success)
        {
            note = "метка места";
            return Finish(gPlace.Groups[1].Value, gPlace.Groups[2].Value, 1, 1, out lat, out lon, out error);
        }

        Match m;
        if ((m = Regex.Match(s, $@"[?&](?:q|ll|query|center)=({Num}),\s*({Num})")).Success ||
            (m = Regex.Match(s, $@"^geo:({Num}),({Num})", RegexOptions.IgnoreCase)).Success ||
            (m = Regex.Match(s, @"^([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)")).Success)
        {
            return Finish(m.Groups[1].Value, m.Groups[2].Value, 1, 1, out lat, out lon, out error);
        }

        m = Regex.Match(s, @"(\d+(?:[.,]\d+)?)\s*°?\s*([NSns])[\s,;]*(\d+(?:[.,]\d+)?)\s*°?\s*([EWew])");
        if (m.Success)
        {
            var sl = char.ToUpperInvariant(m.Groups[2].Value[0]) == 'S' ? -1 : 1;
            var sn = char.ToUpperInvariant(m.Groups[4].Value[0]) == 'W' ? -1 : 1;
            return Finish(m.Groups[1].Value, m.Groups[3].Value, sl, sn, out lat, out lon, out error);
        }

        m = Regex.Match(s, @"^\s*(-?\d{1,3}(?:[.,]\d+)?)\s*[,;\s]\s*(-?\d{1,3}(?:[.,]\d+)?)\s*$");
        if (m.Success) return Finish(m.Groups[1].Value, m.Groups[2].Value, 1, 1, out lat, out lon, out error);

        error = "Не удалось распознать координаты. Подойдут ссылка OpenStreetMap или Google Maps либо запись «40.9954, 69.3646».";
        return false;
    }

    /// <summary>Если в ссылке есть второй набор координат и он отличается от взятого, сообщаем, что он проигнорирован.</summary>
    static string OtherNote(Match other, Match taken, string otherName)
    {
        if (!other.Success) return "";
        if (TryParseNumber(other.Groups[1].Value, out var a) && TryParseNumber(other.Groups[2].Value, out var b) &&
            TryParseNumber(taken.Groups[1].Value, out var c) && TryParseNumber(taken.Groups[2].Value, out var d) &&
            Math.Abs(a - c) < 1e-5 && Math.Abs(b - d) < 1e-5) return "";
        return $"; {otherName} ({other.Groups[1].Value}, {other.Groups[2].Value}) не учтён — это прежнее место";
    }

    static bool Finish(string a, string b, int sa, int sb, out double lat, out double lon, out string error)
    {
        lat = lon = 0;
        if (!TryParseNumber(a, out lat) || !TryParseNumber(b, out lon)) { error = "Некорректные числа"; return false; }
        lat *= sa;
        lon *= sb;
        return Validate(lat, lon, out error);
    }
}
