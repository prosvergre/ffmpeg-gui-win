using System.Collections.Concurrent;

namespace FfmpegGui.Core;

public static class EncodeQueue
{
    /// <summary>Операции, где видео не перекодируется (копирование потоков).</summary>
    public static bool IsCopyOp(Operation op) => op is Operation.StripOnly or Operation.Volume or Operation.Cut;

    /// <summary>
    /// Обрабатывает очередь. Сжатие (и нарезка со сжатием): CPU — один рабочий на CPU, GPU — один на NVENC,
    /// Both — два параллельно. Режимы без перекодирования — один рабочий.
    /// </summary>
    public static async Task RunAsync(FfmpegPaths ff, IReadOnlyList<JobItem> jobs, EncodeSettings s, GpuInfo gpu, CancellationToken ct)
    {
        var isCut = s.Operation is Operation.Cut or Operation.CutEncode;
        var todo = jobs
            .Where(j => j.State is JobState.Pending or JobState.Failed or JobState.Cancelled)
            .Where(j => !isCut || j.Clips.Count > 0)
            .ToList();
        foreach (var j in todo)
        {
            j.State = JobState.Pending;
            j.Status = "В очереди";
            j.Percent = 0;
            j.EtaText = "";
            j.ResultText = "";
            j.EngineText = "";
        }
        var q = new ConcurrentQueue<JobItem>(todo);

        var gpuOk = s.Codec == VideoCodec.H264 ? gpu.H264 : gpu.Hevc;
        var engines = new List<Engine>();
        if (IsCopyOp(s.Operation))
        {
            engines.Add(Engine.Cpu);
        }
        else
        {
            switch (s.Mode)
            {
                case EncodeMode.Cpu: engines.Add(Engine.Cpu); break;
                case EncodeMode.Gpu: engines.Add(Engine.Gpu); break;
                default:
                    if (gpuOk) engines.Add(Engine.Gpu);
                    engines.Add(Engine.Cpu);
                    break;
            }
        }

        async Task Worker(Engine engine)
        {
            while (!ct.IsCancellationRequested && q.TryDequeue(out var job))
                await ProcessAsync(ff, job, s, engine, gpuOk, ct);
        }

        ThermalGuard.Start(s);
        try
        {
            await Task.WhenAll(engines.Select(e => Task.Run(() => Worker(e))));
        }
        finally
        {
            ThermalGuard.Stop();
        }

        foreach (var j in q)
        {
            j.State = JobState.Cancelled;
            j.Status = "Отменено";
        }
    }

    static async Task ProcessAsync(FfmpegPaths ff, JobItem job, EncodeSettings s, Engine engine, bool gpuOk, CancellationToken ct)
    {
        job.State = JobState.Running;
        job.Status = "Анализ…";
        job.Percent = 0;
        job.EngineText = IsCopyOp(s.Operation) ? "copy" : engine == Engine.Gpu ? "GPU" : "CPU";
        try
        {
            var info = job.Info ?? await Probe.RunAsync(ff.Ffprobe, job.Path, ct);
            if (info == null) { job.Fail("Не удалось прочитать видео (ffprobe)"); return; }
            job.Info = info;

            if (!IsCopyOp(s.Operation) && engine == Engine.Gpu && !gpuOk)
            {
                job.Fail("GPU-кодирование недоступно для выбранного кодека (проверьте драйвер NVIDIA)");
                return;
            }

            if (s.Operation is Operation.Cut or Operation.CutEncode)
            {
                await ProcessCutAsync(ff, job, info, s, engine, ct);
                return;
            }

            var part = OutputNaming.PartPath(job.Path, s);
            List<string> args;
            if (s.Operation == Operation.Compress)
            {
                args = CommandBuilder.Build(job.Path, part, info, s, engine);
            }
            else if (s.Operation == Operation.StripOnly)
            {
                if (!s.AnyMetadataAction) { job.Fail("Не выбрано, что менять или удалять (раздел «Метаданные»)"); return; }
                var eff = s.Clone();
                eff.StripEnabled = true;
                args = CommandBuilder.BuildCopy(job.Path, part, info, eff, OutputNaming.Container(job.Path, s).Format, null);
            }
            else
            {
                if (!info.HasAudio) { job.Fail("В этом видео нет звука"); return; }
                job.Status = s.VolumeMode == VolumeMode.LoudNorm ? "Измерение громкости…" : "Подготовка…";
                var af = await AudioFilters.BuildAsync(ff.Ffmpeg, info, s, ct);
                args = CommandBuilder.BuildCopy(job.Path, part, info, s, OutputNaming.Container(job.Path, s).Format, af);
            }

            var geo = await OutputNaming.ResolveGeoAsync(info, s, ct);
            job.Status = s.Operation == Operation.Compress ? "Сжатие…" : "Обработка…";

            var r = await Encoder.RunAsync(ff.Ffmpeg, info, part, args, s.LowPriority, p =>
            {
                job.Percent = p.Percent;
                job.Speed = p.Speed;
                job.EtaText = p.Eta is { } e ? "≈ " + Format.Duration(e) : "";
            }, ct);

            if (r.Success)
            {
                job.OutputPath = OutputNaming.Finalize(part, info, s, engine, r.OutputSize, geo);
                var delta = info.SizeBytes > 0 ? 100.0 * r.OutputSize / info.SizeBytes - 100 : 0;
                job.Percent = 100;
                job.EtaText = "";
                job.ResultText = $"{Format.Size(info.SizeBytes)} → {Format.Size(r.OutputSize)} ({delta:+0;-0;0}%)";
                job.Status = "Готово";
                job.State = JobState.Done;
            }
            else if (r.Cancelled)
            {
                job.State = JobState.Cancelled;
                job.Status = "Отменено";
                job.EtaText = "";
            }
            else
            {
                job.Fail(r.Error ?? "Неизвестная ошибка");
            }
        }
        catch (OperationCanceledException)
        {
            job.State = JobState.Cancelled;
            job.Status = "Отменено";
        }
        catch (Exception ex)
        {
            job.Fail(ex.Message);
        }
    }

    /// <summary>Нарезка: каждый клип — отдельный файл. Без перекодирования границы привязываются к ключевым кадрам.</summary>
    static async Task ProcessCutAsync(FfmpegPaths ff, JobItem job, MediaInfo info, EncodeSettings s, Engine engine, CancellationToken ct)
    {
        var encode = s.Operation == Operation.CutEncode;
        var clips = job.Clips.OrderBy(c => c.Start).ToList();
        if (clips.Count == 0) { job.Fail("Для этого файла не заданы клипы"); return; }

        IReadOnlyList<double>? keys = null;
        if (!encode && s.CutSnapToKeyframes)
        {
            job.Status = "Поиск ключевых кадров…";
            keys = await KeyframeIndex.ProbeAsync(ff.Ffprobe, job.Path, ct);
        }
        var geo = await OutputNaming.ResolveGeoAsync(info, s, ct);
        var container = OutputNaming.Container(job.Path, s).Format;
        long total = 0;
        var n = clips.Count;

        for (var i = 0; i < n; i++)
        {
            ct.ThrowIfCancellationRequested();
            var c = clips[i];
            var start = c.Start;
            var end = info.DurationSec > 0 ? Math.Min(c.End, info.DurationSec) : c.End;
            if (keys != null) (start, end) = KeyframeIndex.Snap(keys, start, end, info.DurationSec);
            var len = end - start;
            if (len < 0.1) { job.Fail($"Клип {i + 1} слишком короткий"); return; }

            var part = OutputNaming.PartPath(job.Path, s);
            var clipInfo = info with { DurationSec = len };
            var args = encode
                ? CommandBuilder.Build(job.Path, part, info, s, engine)
                : CommandBuilder.BuildCopy(job.Path, part, info, s, container, null);
            CommandBuilder.InsertRange(args, start, len, !encode);

            job.Status = $"Клип {i + 1} из {n}…";
            var idx = i;
            var r = await Encoder.RunAsync(ff.Ffmpeg, clipInfo, part, args, s.LowPriority, p =>
            {
                job.Percent = (idx + p.Percent / 100) / n * 100;
                job.Speed = p.Speed;
                job.EtaText = p.Eta is { } e ? "≈ " + Format.Duration(e) : "";
            }, ct);

            if (r.Cancelled)
            {
                job.State = JobState.Cancelled;
                job.Status = "Отменено";
                job.EtaText = "";
                return;
            }
            if (!r.Success) { job.Fail($"Клип {i + 1}: {r.Error ?? "неизвестная ошибка"}"); return; }

            job.OutputPath = OutputNaming.Finalize(part, info, s, engine, r.OutputSize, geo, $"clip{i + 1:00}");
            total += r.OutputSize;
        }

        job.Percent = 100;
        job.EtaText = "";
        job.ResultText = $"{n} клип. → {Format.Size(total)}";
        job.Status = "Готово";
        job.State = JobState.Done;
    }
}
