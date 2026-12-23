using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using FfmpegGui.Core;

namespace FfmpegGui.App;

internal static class SingleInstance
{
    public const string PipeName = "ffmpeg-gui-win.pipe";

    public static bool Forward(CliOptions o)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            c.Connect(5000);
            using var w = new StreamWriter(c, new UTF8Encoding(false));
            w.WriteLine(o.AutoRun ? "RUN" : "ADD");
            foreach (var f in o.Files) w.WriteLine(f);
            w.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }
}

internal static class Program
{
    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int processId);

    static readonly HashSet<string> NoGuiCommands = new() { "probe", "profiles", "register", "unregister", "sendto-add", "sendto-remove", "download-ffmpeg", "help" };

    [STAThread]
    static int Main(string[] args)
    {
        var settings = SettingsStore.Load();
        var opts = CliArgs.Parse(args, settings);

        if (opts.Error != null || opts.Headless || NoGuiCommands.Contains(opts.Command))
        {
            AttachConsole(-1);
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
            return CliRunner.RunAsync(opts).GetAwaiter().GetResult();
        }

        using var mutex = new Mutex(true, "ffmpeg-gui-win.single-instance", out var first);
        if (!first && opts.Files.Count > 0 && SingleInstance.Forward(opts))
            return 0;

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new MainWindow(opts, first));
    }
}
