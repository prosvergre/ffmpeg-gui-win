using System.Text.Json;

namespace FfmpegGui.Core;

/// <summary>Положение и размер окна (ui.json рядом с программой, иначе в LocalAppData).</summary>
public sealed class UiState
{
    public bool Valid { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public static class UiStateStore
{
    static string Portable => Path.Combine(SettingsStore.AppDir, "ui.json");
    static string Fallback => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ffmpeg-gui-win", "ui.json");

    public static UiState Load()
    {
        foreach (var p in new[] { Portable, Fallback })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var s = JsonSerializer.Deserialize<UiState>(File.ReadAllText(p));
                if (s != null) return s;
            }
            catch { }
        }
        return new UiState();
    }

    public static void Save(UiState s)
    {
        var json = JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true });
        try { File.WriteAllText(Portable, json); }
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
}
