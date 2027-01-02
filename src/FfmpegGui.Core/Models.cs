using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Runtime.CompilerServices;

namespace FfmpegGui.Core;

public enum EncodeMode { Cpu, Gpu, Both }
public enum VideoCodec { H264, Hevc }
public enum AudioMode { Aac, Copy, None }
public enum Engine { Cpu, Gpu }
public enum JobState { Pending, Running, Done, Failed, Cancelled }
public enum DenoiseLevel { Off, Light, Medium, Strong }
public enum Operation { Compress, StripOnly, Volume, Cut, CutEncode }
public enum VolumeMode { Gain, LoudNorm, DynNorm }
public enum ThermalMode { Fixed, Auto }
public enum ThermalSource { Auto, LibreHardwareMonitor, OpenHardwareMonitor, WindowsZones }

/// <summary>Все настройки сжатия. Сохраняются в settings.json рядом с программой.</summary>
public sealed class EncodeSettings
{
    /// <summary>Что делаем с файлами. Не сохраняется: программа всегда стартует в режиме сжатия.</summary>
    [JsonIgnore] public Operation Operation { get; set; } = Operation.Compress;
    public VolumeMode VolumeMode { get; set; } = VolumeMode.Gain;
    /// <summary>Громкость в процентах (100 = как в оригинале).</summary>
    public int VolumePercent { get; set; } = 150;
    /// <summary>Нарезка без перекодирования: границы клипов по ближайшим ключевым кадрам.</summary>
    public bool CutSnapToKeyframes { get; set; } = true;

    /// <summary>Положение окна и прочее состояние интерфейса (хранится в том же settings.json).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UiState? Ui { get; set; }

    /// <summary>Запускать ffmpeg с пониженным приоритетом, чтобы компьютер не тормозил.</summary>
    public bool LowPriority { get; set; } = true;

    // Охлаждение процессора: ограничение числа ядер для ffmpeg
    public bool ThermalEnabled { get; set; }
    public ThermalMode ThermalMode { get; set; } = ThermalMode.Auto;
    /// <summary>Максимум ядер (0 = все). В режиме Fixed — постоянный лимит, в Auto — верхняя граница.</summary>
    public int ThermalMaxCores { get; set; }
    public int ThermalMinCores { get; set; } = 1;
    public int ThermalLimitC { get; set; } = 85;
    public ThermalSource ThermalSource { get; set; } = ThermalSource.Auto;

    /// <summary>Правки метаданных (название, автор, дата, координаты…).</summary>
    public MetadataEdits Meta { get; set; } = new();

    [JsonIgnore]
    public bool AnyMetadataAction => AnyStripSelected || !Meta.IsEmpty;

    [JsonIgnore]
    public bool AnyStripSelected => StripLocation || StripDates || StripDevice || StripOther || StripStreamTags || StripChapters;

    public EncodeSettings Clone()
    {
        var c = (EncodeSettings)MemberwiseClone();
        c.Meta = Meta.Clone();
        c.Ui = null;
        return c;
    }

    /// <summary>Копирует все настройки (включая режим работы) из другого набора.</summary>
    public void CopyFrom(EncodeSettings other)
    {
        foreach (var p in typeof(EncodeSettings).GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
            if (p.CanRead && p.CanWrite && p.Name != nameof(Ui)) p.SetValue(this, p.GetValue(other));
        Meta = other.Meta.Clone();
    }

    public EncodeMode Mode { get; set; } = EncodeMode.Cpu;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    /// <summary>CRF для CPU (x264/x265). Больше = меньше файл.</summary>
    public int Quality { get; set; } = 28;
    /// <summary>CQ для NVENC. Шкала отличается от CRF x264: для сопоставимого размера нужны значения заметно выше.</summary>
    public int GpuQuality { get; set; } = 36;
    public string CpuPreset { get; set; } = "slow";
    /// <summary>Ограничение короткой стороны кадра (0 = как в оригинале).</summary>
    public int MaxShortSide { get; set; } = 0;
    /// <summary>Ограничение fps (0 = как в оригинале).</summary>
    public int MaxFps { get; set; } = 0;
    public DenoiseLevel Denoise { get; set; } = DenoiseLevel.Off;
    public AudioMode Audio { get; set; } = AudioMode.Aac;
    public int AudioKbps { get; set; } = 128;
    public bool SaveBesideOriginal { get; set; } = true;
    public string OutputFolder { get; set; } = "";
    public string Suffix { get; set; } = "_compressed";
    /// <summary>Даты создания/изменения результата = оригинал + 1 секунда.</summary>
    public bool ShiftFileTimes { get; set; } = true;

    // Что добавлять к имени результата
    public bool NameDate { get; set; }
    public bool NameCoords { get; set; }
    public bool NameGeo { get; set; }
    public bool NameResolution { get; set; }
    public bool NameCodec { get; set; }
    public bool NameBitrate { get; set; }
    public bool NameParams { get; set; }

    // Удаление данных из контейнера (по умолчанию выключено)
    public bool StripEnabled { get; set; }
    public bool StripLocation { get; set; } = true;
    public bool StripDates { get; set; }
    public bool StripDevice { get; set; }
    public bool StripOther { get; set; }
    public bool StripStreamTags { get; set; }
    public bool StripChapters { get; set; }
}

public sealed record MediaInfo(
    string Path, double DurationSec, int Width, int Height, int Rotation,
    double Fps, string CodecName, string PixFmt, long VideoBitrate, bool HasAudio, long SizeBytes,
    DateTime? CreationUtc = null, double? Latitude = null, double? Longitude = null,
    IReadOnlyList<string>? GlobalTags = null, IReadOnlyList<string>? VideoTags = null, IReadOnlyList<string>? AudioTags = null,
    IReadOnlyDictionary<string, string>? GlobalTagValues = null, IReadOnlyDictionary<string, string>? VideoTagValues = null,
    IReadOnlyDictionary<string, string>? AudioTagValues = null)
{
    public bool Swapped => Math.Abs(Rotation) % 180 == 90;
    public int DisplayWidth => Swapped ? Height : Width;
    public int DisplayHeight => Swapped ? Width : Height;

    public string Summary =>
        $"{DisplayWidth}x{DisplayHeight}, {Fps:0.#} к/с, {CodecName.ToUpperInvariant()}, " +
        $"{VideoBitrate / 1e6:0.#} Мбит/с, {Format.Duration(TimeSpan.FromSeconds(DurationSec))}, {Format.Size(SizeBytes)}";
}

public sealed class ClipRange
{
    public double Start { get; set; }
    public double End { get; set; }
    public double Duration => End - Start;
}

public sealed record FfmpegPaths(string Ffmpeg, string Ffprobe, string Source);

public sealed record GpuInfo(bool H264, bool Hevc, string Message, string Details = "")
{
    public bool Any => H264 || Hevc;
    public static GpuInfo None(string message, string details = "") => new(false, false, message, details);
}

public sealed class JobItem : INotifyPropertyChanged
{
    public JobItem(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
    }

    public string Path { get; }
    public string Name { get; }
    public string? OutputPath { get; set; }
    public string? Error { get; set; }

    MediaInfo? _info;
    public MediaInfo? Info
    {
        get => _info;
        set { if (Set(ref _info, value)) OnPropertyChanged(nameof(InfoText)); }
    }
    public string InfoText => _info?.Summary ?? "";

    JobState _state = JobState.Pending;
    public JobState State { get => _state; set => Set(ref _state, value); }

    string _status = "В очереди";
    public string Status { get => _status; set => Set(ref _status, value); }

    double _percent;
    public double Percent { get => _percent; set => Set(ref _percent, value); }

    string _engineText = "";
    public string EngineText { get => _engineText; set => Set(ref _engineText, value); }

    string _etaText = "";
    public string EtaText { get => _etaText; set => Set(ref _etaText, value); }

    /// <summary>Клипы нарезки этого файла (не сохраняются).</summary>
    public List<ClipRange> Clips { get; private set; } = new();
    public double ClipSeconds => Clips.Sum(c => c.Duration);
    public string ClipsText => Clips.Count == 0 ? "" : $"{Clips.Count} клип. ({Format.Duration(TimeSpan.FromSeconds(ClipSeconds))})";
    public void SetClips(IEnumerable<ClipRange> clips)
    {
        Clips = clips.OrderBy(c => c.Start).ToList();
        OnPropertyChanged(nameof(ClipsText));
    }

    string _estimateText = "";
    public string EstimateText { get => _estimateText; set => Set(ref _estimateText, value); }

    /// <summary>Текущая скорость кодирования (в «реальных секундах видео» за секунду).</summary>
    public double Speed { get; set; }

    string _resultText = "";
    public string ResultText { get => _resultText; set => Set(ref _resultText, value); }

    public void Fail(string message)
    {
        Error = message;
        State = JobState.Failed;
        var first = message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? message;
        Status = "Ошибка: " + first;
        EtaText = "";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public static class Format
{
    public static string Size(long bytes) =>
        bytes >= 1073741824L ? $"{bytes / 1073741824.0:0.##} ГБ" :
        bytes >= 1048576L ? $"{bytes / 1048576.0:0.#} МБ" :
        $"{bytes / 1024.0:0} КБ";

    /// <summary>«≈ 148 МБ (128–168)».</summary>
    public static string EstimateRange(double low, double mid, double high)
    {
        double unit = 1024.0;
        var name = "КБ";
        var f = "0";
        if (mid >= 1073741824.0) { unit = 1073741824.0; name = "ГБ"; f = "0.##"; }
        else if (mid >= 1048576.0) { unit = 1048576.0; name = "МБ"; f = "0.#"; }
        return $"≈ {(mid / unit).ToString(f)} {name} ({(low / unit).ToString(f)}–{(high / unit).ToString(f)})";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
