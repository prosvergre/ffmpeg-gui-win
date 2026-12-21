using System.Collections.Concurrent;

namespace FfmpegGui.Core;

public static class EncodeQueue
{
    /// <summary>
    /// Обрабатывает очередь. Режим CPU — один рабочий на CPU, GPU — один на NVENC,
    /// Both — два рабочих параллельно (один на GPU, другой на CPU), файлы разбираются из общей очереди.
    /// </summary>
    public static async Task RunAsync(FfmpegPaths ff, IReadOnlyList<JobItem> jobs, EncodeSettings s, GpuInfo gpu, CancellationToken ct)
    {
        var todo = jobs.Where(j => j.State is JobState.Pending or JobState.Failed or JobState.Cancelled).ToList();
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
        switch (s.Mode)
        {
            case EncodeMode.Cpu: engines.Add(Engine.Cpu); break;
            case EncodeMode.Gpu: engines.Add(Engine.Gpu); break;
            default:
                if (gpuOk) engines.Add(Engine.Gpu);
                engines.Add(Engine.Cpu);
                break;
        }

        async Task Worker(Engine engine)
        {
            while (!ct.IsCancellationRequested && q.TryDequeue(out var job))
                await ProcessAsync(ff, job, s, engine, gpuOk, ct);
        }

        await Task.WhenAll(engines.Select(e => Task.Run(() => Worker(e))));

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
        job.EngineText = engine == Engine.Gpu ? "GPU" : "CPU";
        try
        {
            var info = job.Info ?? await Probe.RunAsync(ff.Ffprobe, job.Path, ct);
            if (info == null) { job.Fail("Не удалось прочитать видео (ffprobe)"); return; }
            job.Info = info;

            if (engine == Engine.Gpu && !gpuOk)
            {
                job.Fail("GPU-кодирование недоступно для выбранного кодека (проверьте драйвер NVIDIA)");
                return;
            }

            var geo = await OutputNaming.ResolveGeoAsync(info, s, ct);
            var part = OutputNaming.PartPath(job.Path, s);
            job.Status = "Сжатие…";

            var r = await Encoder.RunAsync(ff.Ffmpeg, info, part, s, engine, p =>
            {
                job.Percent = p.Percent;
                job.EtaText = p.Eta is { } e ? "≈ " + Format.Duration(e) : "";
            }, ct);

            if (r.Success)
            {
                job.OutputPath = OutputNaming.Finalize(part, info, s, engine, r.OutputSize, geo);
                var delta = info.SizeBytes > 0 ? 100.0 * r.OutputSize / info.SizeBytes - 100 : 0;
                job.Percent = 100;
                job.EtaText = "";
                job.ResultText = $"{Format.Size(info.SizeBytes)} → {Format.Size(r.OutputSize)} ({delta:+0;-0}%)";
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
}
