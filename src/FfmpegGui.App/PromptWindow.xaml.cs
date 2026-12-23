using System.Windows;

namespace FfmpegGui.App;

public partial class PromptWindow : Window
{
    public PromptWindow() => InitializeComponent();

    /// <summary>Простой диалог ввода строки. Возвращает null при отмене.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial)
    {
        var w = new PromptWindow { Owner = owner, Title = title };
        w.PromptText.Text = prompt;
        w.Input.Text = initial;
        w.Loaded += (_, _) => { w.Input.Focus(); w.Input.SelectAll(); };
        return w.ShowDialog() == true ? w.Input.Text.Trim() : null;
    }

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
