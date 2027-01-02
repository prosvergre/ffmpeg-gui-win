using Microsoft.Win32;

namespace FfmpegGui.Core;

/// <summary>Интеграция с проводником без прав администратора: контекстное меню (HKCU) и «Отправить» (SendTo).</summary>
public static class ShellIntegration
{
    public static readonly string[] VideoExtensions =
    {
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".3gp", ".mts", ".m2ts", ".wmv", ".flv", ".ts",
    };

    const string VerbOpen = "FfmpegGuiWin.Open";
    const string VerbQuick = "FfmpegGuiWin.Quick";
    const string SendToName = "ffmpeg-gui-win.lnk";
    const string OldSendToName = "ffmpeg-gui-win (сжать).lnk";

    static string KeyPath(string ext, string verb) => $@"Software\Classes\SystemFileAssociations\{ext}\shell\{verb}";

    const string OpenWithApp = "ffmpeg-gui-win.exe";

    /// <summary>Добавляет программу в список «Открыть с помощью» для видеофайлов (без смены программы по умолчанию).</summary>
    public static void RegisterOpenWith(string exe)
    {
        using var app = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{OpenWithApp}");
        app.SetValue("FriendlyAppName", "ffmpeg-gui-win");
        using (var cmd = app.CreateSubKey(@"shell\open\command")) cmd.SetValue("", $"\"{exe}\" compress \"%1\"");
        using (var icon = app.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
        using var types = app.CreateSubKey("SupportedTypes");
        foreach (var ext in VideoExtensions)
        {
            types.SetValue(ext, "");
            using var list = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithList\{OpenWithApp}");
        }
    }

    public static void UnregisterOpenWith()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\Applications\{OpenWithApp}", false);
        foreach (var ext in VideoExtensions)
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ext}\OpenWithList\{OpenWithApp}", false);
    }

    public static void RegisterContextMenu(string exe)
    {
        RegisterOpenWith(exe);
        foreach (var ext in VideoExtensions)
        {
            Add(ext, VerbOpen, "Сжать видео… (ffmpeg-gui-win)", $"\"{exe}\" compress \"%1\"", exe);
            Add(ext, VerbQuick, "Сжать видео сразу (последние настройки)", $"\"{exe}\" compress --run \"%1\"", exe);
        }

        static void Add(string ext, string verb, string title, string command, string icon)
        {
            using var k = Registry.CurrentUser.CreateSubKey(KeyPath(ext, verb));
            k.SetValue("", title);
            k.SetValue("Icon", $"\"{icon}\"");
            using var c = k.CreateSubKey("command");
            c.SetValue("", command);
        }
    }

    public static void UnregisterContextMenu()
    {
        UnregisterOpenWith();
        foreach (var ext in VideoExtensions)
        {
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath(ext, VerbOpen), false);
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath(ext, VerbQuick), false);
        }
    }

    public static bool IsContextMenuRegistered()
    {
        using var k = Registry.CurrentUser.OpenSubKey(KeyPath(".mp4", VerbOpen));
        return k != null;
    }

    static string SendToPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), SendToName);

    public static void AddSendTo(string exe)
    {
        RemoveSendTo(); // заодно убираем старый ярлык прежних версий
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell недоступен");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(SendToPath);
        link.TargetPath = exe;
        link.Arguments = "compress"; // открывает окно: параметры настраиваются, запуск — кнопкой
        link.WorkingDirectory = Path.GetDirectoryName(exe);
        link.IconLocation = exe + ",0";
        link.Description = "Открыть видео в ffmpeg-gui-win";
        link.Save();
    }

    public static void RemoveSendTo()
    {
        if (File.Exists(SendToPath)) File.Delete(SendToPath);
        var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), OldSendToName);
        if (File.Exists(old)) File.Delete(old);
    }
}
