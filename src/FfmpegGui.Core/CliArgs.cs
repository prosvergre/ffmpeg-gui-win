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
        "compress", "strip", "meta", "volume", "profiles", "probe", "register", "unregister", "sendto-add", "sendto-remove", "download-ffmpeg", "help",
    };

    public const string Help = @"ffmpeg-gui-win — сжатие видео (ffmpeg)

Использование:
  ffmpeg-gui-win.exe [команда] [файлы] [параметры]

Команды:
  compress <файлы>     сжать файлы (по умолчанию открывает окно; с --cli — без окна)
  strip, meta <файлы>  только метаданные: удалить и/или изменить (без перекодирования, быстро)
  volume <файлы>       только изменить громкость (видео не перекодируется)
  profiles             список сохранённых профилей настроек
  probe <файл>         показать информацию о видео
  register             добавить пункты в контекстное меню проводника (без прав администратора)
  unregister           убрать их
  sendto-add           добавить ярлык в меню «Отправить»
  sendto-remove        убрать ярлык
  download-ffmpeg      скачать ffmpeg рядом с программой
  help                 эта справка

Параметры compress (по умолчанию — из settings.json):
  --profile ИМЯ        взять настройки из профиля (имя в кавычках), остальные параметры его переопределяют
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
  --denoise off|light|medium|strong  шумоподавление (hqdn3d)
  --name список        добавить к имени: date,coords,geo,res,codec,bitrate,params (через запятую)
  --strip список       удалить данные: all или gps,dates,device,other,tracks,chapters
  --title/--author/--comment/--description/--copyright ТЕКСТ  записать тег ({name} — имя файла, {date} — дата съёмки)
  --clear список       очистить: title,author,comment,description,copyright,location
  --date ""ГГГГ-ММ-ДД ЧЧ:ММ:СС""  задать дату съёмки (по часам компьютера)
  --shift-date +3:00   сдвинуть дату съёмки (+3:00, -0:30, +3h, -90m)
  --date-from-file     взять дату съёмки из даты изменения файла
  --location ""40.99, 69.36""  координаты (можно ссылку OSM/Google Maps) или clear
  --strip-metadata     то же, что --strip all
  --out ПАПКА          сохранять в указанную папку
  --beside             сохранять рядом с оригиналом
  --suffix TEXT        суффикс имени результата (по умолчанию _compressed)
  --volume N           громкость в процентах (100 = как в оригинале), для команды volume
  --normalize loudnorm|dynaudnorm  нормализация громкости вместо --volume
  --low-priority / --normal-priority  приоритет процесса ffmpeg (по умолчанию низкий)
  --max-cores N        ограничить ffmpeg N ядрами процессора
  --thermal-limit N    автоматически уменьшать число ядер при температуре выше N °C (гистерезис 5 °C)
  --no-thermal         отключить ограничение по ядрам/температуре
  --no-time-shift      не менять даты результата (иначе: даты оригинала + 1 с)

Примечание: exe — оконное приложение, поэтому в cmd используйте  start /wait ffmpeg-gui-win.exe ... --cli
или запускайте из PowerShell:  Start-Process -Wait -NoNewWindow ...
";

    static void ClearFields(MetadataEdits m, string list)
    {
        foreach (var it in list.ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (it)
            {
                case "title": m.Title.Mode = FieldMode.Clear; break;
                case "author": m.Artist.Mode = FieldMode.Clear; break;
                case "comment": m.Comment.Mode = FieldMode.Clear; break;
                case "description": m.Description.Mode = FieldMode.Clear; break;
                case "copyright": m.Copyright.Mode = FieldMode.Clear; break;
                case "location": m.LocationMode = FieldMode.Clear; break;
                default: throw new ArgumentException($"Неизвестный пункт --clear: {it}");
            }
        }
    }

    static void SetStrip(EncodeSettings s, string list)
    {
        s.StripEnabled = true;
        var all = list.Trim().ToLowerInvariant() == "all";
        s.StripLocation = s.StripDates = s.StripDevice = s.StripOther = s.StripStreamTags = s.StripChapters = all;
        if (all) return;
        foreach (var it in list.ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (it)
            {
                case "gps": case "location": s.StripLocation = true; break;
                case "dates": case "date": s.StripDates = true; break;
                case "device": s.StripDevice = true; break;
                case "other": s.StripOther = true; break;
                case "tracks": s.StripStreamTags = true; break;
                case "chapters": s.StripChapters = true; break;
                default: throw new ArgumentException($"Неизвестный пункт --strip: {it}");
            }
        }
    }

    static void SetName(EncodeSettings s, string list)
    {
        s.NameDate = s.NameCoords = s.NameGeo = s.NameResolution = s.NameCodec = s.NameBitrate = s.NameParams = false;
        foreach (var it in list.ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (it)
            {
                case "date": s.NameDate = true; break;
                case "coords": s.NameCoords = true; break;
                case "geo": s.NameGeo = true; break;
                case "res": case "resolution": s.NameResolution = true; break;
                case "codec": s.NameCodec = true; break;
                case "bitrate": s.NameBitrate = true; break;
                case "params": s.NameParams = true; break;
                default: throw new ArgumentException($"Неизвестный пункт --name: {it}");
            }
        }
    }

    public static CliOptions Parse(string[] args, EncodeSettings settings)
    {
        var o = new CliOptions { Settings = settings };
        var s = settings;
        try
        {
            // --profile применяем первым, чтобы остальные параметры могли его переопределить
            Operation? profileOp = null;
            for (var k = 0; k < args.Length - 1; k++)
            {
                if (!args[k].Equals("--profile", StringComparison.OrdinalIgnoreCase)) continue;
                var prof = ProfileStore.Find(args[k + 1]) ?? throw new ArgumentException($"Профиль не найден: {args[k + 1]}");
                s.CopyFrom(prof.Settings);
                profileOp = prof.Operation;
            }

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
                        case "--profile": Value(); break;
                        case "--title": s.Meta.Title.Mode = FieldMode.Set; s.Meta.Title.Value = Value(); break;
                        case "--author": s.Meta.Artist.Mode = FieldMode.Set; s.Meta.Artist.Value = Value(); break;
                        case "--comment": s.Meta.Comment.Mode = FieldMode.Set; s.Meta.Comment.Value = Value(); break;
                        case "--description": s.Meta.Description.Mode = FieldMode.Set; s.Meta.Description.Value = Value(); break;
                        case "--copyright": s.Meta.Copyright.Mode = FieldMode.Set; s.Meta.Copyright.Value = Value(); break;
                        case "--clear": ClearFields(s.Meta, Value()); break;
                        case "--date":
                            if (!DateTime.TryParse(Value(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtv))
                                throw new ArgumentException("Дата в формате ГГГГ-ММ-ДД ЧЧ:ММ:СС");
                            s.Meta.DateMode = DateMode.Set;
                            s.Meta.DateLocal = dtv;
                            break;
                        case "--shift-date":
                            if (!MetadataEdits.TryParseShift(Value(), out var shiftv))
                                throw new ArgumentException("Сдвиг даты: например +3:00, -0:30, +3h, -90m");
                            s.Meta.DateMode = DateMode.Shift;
                            s.Meta.ShiftMinutes = shiftv;
                            break;
                        case "--date-from-file": s.Meta.DateMode = DateMode.FromFile; break;
                        case "--location":
                            var locv = Value();
                            if (locv.Equals("clear", StringComparison.OrdinalIgnoreCase)) s.Meta.LocationMode = FieldMode.Clear;
                            else if (GeoParser.TryParse(locv, out var glat, out var glon, out var gerr))
                            {
                                s.Meta.LocationMode = FieldMode.Set;
                                s.Meta.Latitude = glat;
                                s.Meta.Longitude = glon;
                            }
                            else throw new ArgumentException(gerr);
                            break;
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
                        case "--volume": s.VolumeMode = VolumeMode.Gain; s.VolumePercent = Math.Clamp(int.Parse(Value()), 1, 1000); break;
                        case "--normalize":
                            s.VolumeMode = Value().ToLowerInvariant() switch
                            {
                                "loudnorm" => VolumeMode.LoudNorm,
                                "dynaudnorm" => VolumeMode.DynNorm,
                                var n => throw new ArgumentException($"Неизвестный режим нормализации: {n}"),
                            };
                            break;
                        case "--max-cores": s.ThermalEnabled = true; s.ThermalMode = ThermalMode.Fixed; s.ThermalMaxCores = Math.Max(1, int.Parse(Value())); break;
                        case "--thermal-limit": s.ThermalEnabled = true; s.ThermalMode = ThermalMode.Auto; s.ThermalLimitC = Math.Clamp(int.Parse(Value()), 40, 110); break;
                        case "--no-thermal": s.ThermalEnabled = false; break;
                        case "--low-priority": s.LowPriority = true; break;
                        case "--normal-priority": s.LowPriority = false; break;
                        case "--preset": s.CpuPreset = Value(); break;
                        case "--max-side": s.MaxShortSide = int.Parse(Value()); break;
                        case "--max-fps": s.MaxFps = int.Parse(Value()); break;
                        case "--audio":
                            var av = Value().ToLowerInvariant();
                            if (av == "copy") s.Audio = AudioMode.Copy;
                            else if (av == "none") s.Audio = AudioMode.None;
                            else { s.Audio = AudioMode.Aac; s.AudioKbps = int.Parse(av); }
                            break;
                        case "--strip-metadata": SetStrip(s, "all"); break;
                        case "--strip": SetStrip(s, Value()); break;
                        case "--name": SetName(s, Value()); break;
                        case "--denoise":
                            s.Denoise = Value().ToLowerInvariant() switch
                            {
                                "off" => DenoiseLevel.Off,
                                "light" => DenoiseLevel.Light,
                                "medium" => DenoiseLevel.Medium,
                                "strong" => DenoiseLevel.Strong,
                                var d => throw new ArgumentException($"Неизвестный уровень шумоподавления: {d}"),
                            };
                            break;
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
            if (o.Command == "compress") s.Operation = profileOp ?? Operation.Compress;
            else if (o.Command == "" && profileOp != null) s.Operation = profileOp.Value;
            else if (o.Command is "strip" or "meta") s.Operation = Operation.StripOnly;
            else if (o.Command == "volume") s.Operation = Operation.Volume;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            o.Error = ex.Message;
        }
        return o;
    }
}
