namespace FfmpegGui.Core;

public sealed class CliOptions
{
    public string Command { get; set; } = "";
    public List<string> Files { get; } = new();
    public EncodeSettings Settings { get; set; } = new();
    /// <summary>Работать без окна, в консоли.</summary>
    public bool Headless { get; set; }
    /// <summary>В GUI: сразу начать сжатие.</summary>
    public bool AutoRun { get; set; }
    public string? Error { get; set; }
}

public static class CliArgs
{
    static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "compress", "probe", "register", "unregister", "sendto-add", "sendto-remove", "download-ffmpeg", "help",
    };

    public const string Help = @"ffmpeg-gui-win — сжатие видео (ffmpeg)

Использование:
  ffmpeg-gui-win.exe [команда] [файлы] [параметры]

Команды:
  compress <файлы>     сжать файлы (по умолчанию открывает окно; с --cli — без окна)
  probe <файл>         показать информацию о видео
  register             добавить пункты в контекстное меню проводника (без прав администратора)
  unregister           убрать их
  sendto-add           добавить ярлык в меню «Отправить»
  sendto-remove        убрать ярлык
  download-ffmpeg      скачать ffmpeg рядом с программой
  help                 эта справка

Параметры compress (по умолчанию — из settings.json):
  --cli                без окна, прогресс в консоль
  --run                в окне: сразу начать сжатие
  --mode cpu|gpu|both  движок (both = CPU и GPU параллельно на разных файлах)
  --codec h264|h265    видеокодек
  --quality N          CRF для CPU, больше = меньше файл. По умолчанию 28
  --gpu-quality N      CQ для GPU (NVENC), по умолчанию 36
  --preset NAME        пресет CPU: ultrafast … slow … veryslow
  --max-side N         ограничить короткую сторону кадра (1080, 720, …)
  --max-fps N          ограничить частоту кадров
  --audio 128|copy|none  звук: AAC N кбит/с, копировать или убрать
  --strip-metadata     удалить метаданные (в т.ч. GPS)
  --out ПАПКА          сохранять в указанную папку
  --beside             сохранять рядом с оригиналом
  --suffix TEXT        суффикс имени результата (по умолчанию _compressed)
  --no-time-shift      не менять даты результата (иначе: даты оригинала + 1 с)

Примечание: exe — оконное приложение, поэтому в cmd используйте  start /wait ffmpeg-gui-win.exe ... --cli
или запускайте из PowerShell:  Start-Process -Wait -NoNewWindow ...
";

    public static CliOptions Parse(string[] args, EncodeSettings settings)
    {
        var o = new CliOptions { Settings = settings };
        var s = settings;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Value()
                {
                    if (i + 1 >= args.Length) throw new ArgumentException($"Для {a} нужно значение");
                    return args[++i];
                }

                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    switch (a.ToLowerInvariant())
                    {
                        case "--cli": o.Headless = true; break;
                        case "--run": o.AutoRun = true; break;
                        case "--mode":
                            s.Mode = Value().ToLowerInvariant() switch
                            {
                                "cpu" => EncodeMode.Cpu,
                                "gpu" => EncodeMode.Gpu,
                                "both" => EncodeMode.Both,
                                var m => throw new ArgumentException($"Неизвестный режим: {m}"),
                            };
                            break;
                        case "--codec":
                            s.Codec = Value().ToLowerInvariant() switch
                            {
                                "h264" or "x264" or "avc" => VideoCodec.H264,
                                "h265" or "hevc" or "x265" => VideoCodec.Hevc,
                                var c => throw new ArgumentException($"Неизвестный кодек: {c}"),
                            };
                            break;
                        case "--quality": case "--crf":
                            s.Quality = Math.Clamp(int.Parse(Value()), 0, 51);
                            break;
                        case "--gpu-quality": s.GpuQuality = Math.Clamp(int.Parse(Value()), 0, 51); break;
                        case "--preset": s.CpuPreset = Value(); break;
                        case "--max-side": s.MaxShortSide = int.Parse(Value()); break;
                        case "--max-fps": s.MaxFps = int.Parse(Value()); break;
                        case "--audio":
                            var av = Value().ToLowerInvariant();
                            if (av == "copy") s.Audio = AudioMode.Copy;
                            else if (av == "none") s.Audio = AudioMode.None;
                            else { s.Audio = AudioMode.Aac; s.AudioKbps = int.Parse(av); }
                            break;
                        case "--strip-metadata": s.StripMetadata = true; break;
                        case "--out": s.OutputFolder = Path.GetFullPath(Value()); s.SaveBesideOriginal = false; break;
                        case "--beside": s.SaveBesideOriginal = true; break;
                        case "--suffix": s.Suffix = Value(); break;
                        case "--no-time-shift": s.ShiftFileTimes = false; break;
                        default: throw new ArgumentException($"Неизвестный параметр: {a}");
                    }
                }
                else if (a is "-h" or "-?" or "/?")
                {
                    o.Command = "help";
                }
                else if (o.Command == "" && Commands.Contains(a))
                {
                    o.Command = a.ToLowerInvariant();
                }
                else
                {
                    o.Files.Add(Path.GetFullPath(a));
                }
            }
            if (o.Command == "" && o.Files.Count > 0) o.Command = "compress";
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            o.Error = ex.Message;
        }
        return o;
    }
}
