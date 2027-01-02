namespace FfmpegGui.Core;

/// <summary>Положение и размер окна. Хранится внутри settings.json (отдельного файла больше нет).</summary>
public sealed class UiState
{
    public bool Valid { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}
