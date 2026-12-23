using System.Windows;

namespace FfmpegGui.App;

public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
        Body.Text = HelpContent.Text;
    }

    void OnCopyAll(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Body.Text); } catch { }
    }

    void OnClose(object sender, RoutedEventArgs e) => Close();
}
