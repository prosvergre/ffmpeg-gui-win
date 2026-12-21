using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FfmpegGui.Core;

public enum EncodeMode { Cpu, Gpu, Both }
public enum VideoCodec { H264, Hevc }
public enum AudioMode { Aac, Copy, None }
public enum Engine { Cpu, Gpu }
public enum JobState { Pending, Running, Done, Failed, Cancelled }

/// <summary>Все настройки сжатия. Сохраняются в settings.json рядом с программой.</summary>
public sealed class EncodeSettings
{
    public EncodeMode Mode { get; set; } = EncodeMode.Cpu;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    /// <summary>CRF для CPU (x264/x265) или CQ для GPU (NVENC). Больше = меньше файл.</summary>
    public int Quality { get; set; } = 28;
    /// <summary>CQ для NVENC. Шкала отличается от CRF x264: для сопоставимого размера нужны значения заметно выше.</summary>
    public int GpuQuality { get; set; } = 36;
    public string CpuPreset { get; set; } = "slow";
    /// <summary>Ограничение короткой стороны кадра (0 = как в оригинале).</summary>
    public int MaxShortSide { get; set; } = 0;
    /// <summary>Ограничение fps (0 = как в оригинале).</summary>
    public int MaxFps { get; set; } = 0;
    public AudioMode Audio { get; set; } = AudioMode.Aac;
    public int AudioKbps { get; set; } = 128;
    public bool StripMetadata { get; set; } = false;
    public bool SaveBesideOriginal { get; set; } = true;
    public string OutputFolder { get; set; } = "";
    public string Suffix { get; set; } = "_compressed";
    /// <summary>Даты создания/изменения результата = оригинал + 1 секунда.</summary>
    public bool ShiftFileTimes { get; set; } = true;
}

public sealed record MediaInfo(
    string Path, double DurationSec, int Width, int Height, int Rotation,
    double Fps, string CodecName, string PixFmt, long VideoBitrate, bool HasAudio, long SizeBytes)
{
    public bool Swapped => Math.Abs(Rotation) % 180 == 90;
    public int DisplayWidth => Swapped ? Height : Width;
    public int DisplayHeight => Swapped ? Width : Height;

    public string Summary =>
        $"{DisplayWidth}x{DisplayHeight}, {Fps:0.#} к/с, {CodecName.ToUpperInvariant()}, " +
        $"{VideoBitrate / 1e6:0.#} Мбит/с, {Format.Duration(TimeSpan.FromSeconds(DurationSec))}, {Format.Size(SizeBytes)}";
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

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
