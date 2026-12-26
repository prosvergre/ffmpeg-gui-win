namespace FfmpegGui.Core;

/// <summary>Консольный режим: команды без окна.</summary>
public static class CliRunner
{
    public static async Task<int> RunAsync(CliOptions o)
    {
        if (o.Error != null)
        {
            Console.Error.WriteLine("Ошибка: " + o.Error);
            Console.Error.WriteLine("Справка: ffmpeg-gui-win.exe help");
            return 2;
        }

        var exe = Environment.ProcessPath ?? "ffmpeg-gui-win.exe";
        try
        {
            switch (o.Command)
            {
                case "":
                case "help":
                    Console.WriteLine(CliArgs.Help);
                    return 0;
                case "register":
                    ShellIntegration.RegisterContextMenu(exe);
                    Console.WriteLine("Пункты контекстного меню добавлены (в Windows 11 — в «Показать дополнительные параметры»).");
                    return 0;
                case "unregister":
                    ShellIntegration.UnregisterContextMenu();
                    Console.WriteLine("Пункты контекстного меню удалены.");
                    return 0;
                case "sendto-add":
                    ShellIntegration.AddSendTo(exe);
                    Console.WriteLine("Ярлык добавлен в меню «Отправить».");
                    return 0;
                case "sendto-remove":
                    ShellIntegration.RemoveSendTo();
                    Console.WriteLine("Ярлык удалён из меню «Отправить».");
                    return 0;
                case "download-ffmpeg":
                    await FfmpegLocator.DownloadAsync(new Progress<(string Message, double Percent)>(
                        p => Console.WriteLine($"{p.Message} {p.Percent:0}%")), CancellationToken.None);
                    Console.WriteLine("Готово: " + FfmpegLocator.LocalDir);
                    return 0;
                case "profiles":
                    foreach (var p in ProfileStore.Load()) Console.WriteLine(p.Name);
                    return 0;
                case "probe":
                    return await ProbeAsync(o);
                case "compress":
                case "strip":
                case "meta":
                case "volume":
                    return await CompressAsync(o);
                default:
                    Console.Error.WriteLine("Неизвестная команда: " + o.Command);
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Ошибка: " + ex.Message);
            return 1;
        }
    }

    static async Task<int> ProbeAsync(CliOptions o)
    {
        var ff = FfmpegLocator.Find();
        if (ff == null) { Console.Error.WriteLine("ffmpeg не найден. Выполните: download-ffmpeg"); return 3; }
        foreach (var f in o.Files)
        {
            var info = await Probe.RunAsync(ff.Ffprobe, f);
            Console.WriteLine(info == null ? $"{f}: не удалось прочитать" : $"{f}: {info.Summary}");
        }
        return 0;
    }

    static async Task<int> CompressAsync(CliOptions o)
    {
        var ff = FfmpegLocator.Find();
        if (ff == null) { Console.Error.WriteLine("ffmpeg не найден. Выполните: ffmpeg-gui-win.exe download-ffmpeg"); return 3; }
        if (o.Files.Count == 0) { Console.Error.WriteLine("Не указаны файлы."); return 2; }

        var jobs = new List<JobItem>();
        foreach (var f in o.Files)
        {
            if (File.Exists(f)) jobs.Add(new JobItem(f));
            else Console.Error.WriteLine("Файл не найден: " + f);
        }
        if (jobs.Count == 0) return 2;

        var gpu = o.Settings.Operation != Operation.Compress || o.Settings.Mode == EncodeMode.Cpu ? GpuInfo.None("не используется") : await GpuDetector.DetectAsync(ff.Ffmpeg);
        if (o.Settings.Operation == Operation.Compress && o.Settings.Mode != EncodeMode.Cpu)
            Console.WriteLine(gpu.Any ? $"GPU: {gpu.Message} (H.264 {gpu.H264}, H.265 {gpu.Hevc})" : $"GPU недоступен: {gpu.Message}");

        foreach (var job in jobs)
        {
            var last = -1;
            job.PropertyChanged += (_, e) =>
            {
                lock (Console.Out)
                {
                    if (e.PropertyName == nameof(JobItem.Status))
                        Console.WriteLine($"{job.Name}: {job.Status} {job.ResultText}".TrimEnd());
                    else if (e.PropertyName == nameof(JobItem.Percent) && job.State == JobState.Running)
                    {
                        var step = (int)(job.Percent / 10);
                        if (step > last) { last = step; Console.WriteLine($"{job.Name}: {step * 10}% [{job.EngineText}] {job.EtaText}".TrimEnd()); }
                    }
                }
            };
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        await EncodeQueue.RunAsync(ff, jobs, o.Settings, gpu, cts.Token);

        var ok = jobs.Count(j => j.State == JobState.Done);
        Console.WriteLine($"Итого: успешно {ok} из {jobs.Count}.");
        return ok == jobs.Count ? 0 : 1;
    }
}
