using System.Text.Json;
using System.Text.Json.Serialization;

namespace FfmpegGui.Core;

public sealed class Profile
{
    public string Name { get; set; } = "";
    /// <summary>Режим работы хранится отдельно: в самих настройках он не сохраняется.</summary>
    public Operation Operation { get; set; } = Operation.Compress;
    public EncodeSettings Settings { get; set; } = new();
}

/// <summary>Именованные профили настроек в profiles.json (рядом с программой, иначе в LocalAppData).</summary>
public static class ProfileStore
{
    static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    static string Portable => Path.Combine(SettingsStore.AppDir, "profiles.json");
    static string Fallback => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ffmpeg-gui-win", "profiles.json");

    public static List<Profile> Load()
    {
        foreach (var p in new[] { Portable, Fallback })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var list = JsonSerializer.Deserialize<List<Profile>>(File.ReadAllText(p), Opt);
                if (list != null) return list;
            }
            catch { }
        }
        var defaults = Defaults();
        Save(defaults);
        return defaults;
    }

    public static void Save(List<Profile> profiles)
    {
        var json = JsonSerializer.Serialize(profiles, Opt);
        try
        {
            File.WriteAllText(Portable, json);
        }
        catch
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Fallback)!);
                File.WriteAllText(Fallback, json);
            }
            catch { }
        }
    }

    public static Profile? Find(string name) =>
        Load().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Готовые профили для первого запуска.</summary>
    static List<Profile> Defaults() => new()
    {
        new Profile
        {
            Name = "Мессенджер (720p, маленький файл)",
            Settings = new EncodeSettings { Mode = EncodeMode.Cpu, Codec = VideoCodec.H264, Quality = 30, CpuPreset = "medium", MaxShortSide = 720, MaxFps = 30, Audio = AudioMode.Aac, AudioKbps = 96 },
        },
        new Profile
        {
            Name = "Архив (H.265, высокое качество)",
            Settings = new EncodeSettings { Mode = EncodeMode.Cpu, Codec = VideoCodec.Hevc, Quality = 22, CpuPreset = "slow" },
        },
        new Profile
        {
            Name = "Быстро на GPU (H.265)",
            Settings = new EncodeSettings { Mode = EncodeMode.Gpu, Codec = VideoCodec.Hevc, GpuQuality = 36 },
        },
        new Profile
        {
            Name = "Тёмное видео (шумоподавление)",
            Settings = new EncodeSettings { Mode = EncodeMode.Cpu, Codec = VideoCodec.H264, Quality = 26, CpuPreset = "slow", Denoise = DenoiseLevel.Medium },
        },
        new Profile
        {
            Name = "Убрать GPS (без перекодирования)",
            Operation = Operation.StripOnly,
            Settings = new EncodeSettings { StripLocation = true },
        },
        new Profile
        {
            Name = "Нормализовать громкость",
            Operation = Operation.Volume,
            Settings = new EncodeSettings { VolumeMode = VolumeMode.LoudNorm },
        },
    };
}
