using System.Text.Json;
using System.Text.Json.Serialization;

namespace FfmpegGui.Core;

/// <summary>settings.json лежит рядом с exe (портативность); если папка недоступна для записи — в LocalAppData.</summary>
public static class SettingsStore
{
    static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string AppDir =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    static string PortablePath => Path.Combine(AppDir, "settings.json");
    static string FallbackPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ffmpeg-gui-win", "settings.json");

    public static EncodeSettings Load()
    {
        foreach (var p in new[] { PortablePath, FallbackPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var s = JsonSerializer.Deserialize<EncodeSettings>(File.ReadAllText(p), Opt);
                if (s != null) { MigrateUi(s); return s; }
            }
            catch { }
        }
        return new EncodeSettings();
    }

    /// <summary>Переносит состояние окна из прежнего ui.json в settings.json и удаляет старый файл.</summary>
    static void MigrateUi(EncodeSettings s)
    {
        if (s.Ui != null) return;
        try
        {
            foreach (var old in new[]
            {
                Path.Combine(AppDir, "ui.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ffmpeg-gui-win", "ui.json"),
            })
            {
                if (!File.Exists(old)) continue;
                var ui = JsonSerializer.Deserialize<UiState>(File.ReadAllText(old));
                if (ui != null) s.Ui = ui;
                File.Delete(old);
            }
        }
        catch { }
    }

    public static void Save(EncodeSettings s)
    {
        var json = JsonSerializer.Serialize(s, Opt);
        try
        {
            File.WriteAllText(PortablePath, json);
        }
        catch
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath)!);
                File.WriteAllText(FallbackPath, json);
            }
            catch { }
        }
    }
}
