using System.Diagnostics;
using System.Management;
using System.Text;

namespace FfmpegGui.Core;

/// <summary>Источники температуры процессора. Универсального способа без прав администратора в Windows нет.</summary>
public static class TemperatureProbe
{
    /// <summary>Датчики LibreHardwareMonitor / OpenHardwareMonitor (программа должна быть запущена, обычно от администратора).</summary>
    static double? HwMonitor(string ns)
    {
        try
        {
            using var s = new ManagementObjectSearcher(ns, "SELECT Name, Identifier, Value FROM Sensor WHERE SensorType='Temperature'");
            double? max = null;
            foreach (ManagementBaseObject o in s.Get())
            {
                var id = o["Identifier"] as string ?? "";
                if (!id.Contains("cpu", StringComparison.OrdinalIgnoreCase)) continue;
                var v = Convert.ToDouble(o["Value"]);
                if (v is < 1 or > 130) continue;
                max = max == null ? v : Math.Max(max.Value, v);
            }
            return max;
        }
        catch { return null; }
    }

    public static double? FromLibreHardwareMonitor() => HwMonitor(@"root\LibreHardwareMonitor");
    public static double? FromOpenHardwareMonitor() => HwMonitor(@"root\OpenHardwareMonitor");

    /// <summary>Счётчик «Thermal Zone Information» (Кельвины). Не требует прав, но на многих ПК показывает не процессор.</summary>
    public static double? FromWindowsPerf()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            double? max = null;
            foreach (ManagementBaseObject o in s.Get())
            {
                var c = Convert.ToDouble(o["Temperature"]) - 273.15;
                if (c is < 1 or > 130) continue;
                max = max == null ? c : Math.Max(max.Value, c);
            }
            return max;
        }
        catch { return null; }
    }

    /// <summary>ACPI-зоны (десятые доли Кельвина). Обычно нужны права администратора.</summary>
    public static double? FromAcpi()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            double? max = null;
            foreach (ManagementBaseObject o in s.Get())
            {
                var c = Convert.ToDouble(o["CurrentTemperature"]) / 10.0 - 273.15;
                if (c is < 1 or > 130) continue;
                max = max == null ? c : Math.Max(max.Value, c);
            }
            return max;
        }
        catch { return null; }
    }

    public static IEnumerable<(string Name, Func<double?> Read)> Sources(ThermalSource src)
    {
        var all = new (string, Func<double?>, ThermalSource)[]
        {
            ("LibreHardwareMonitor", FromLibreHardwareMonitor, ThermalSource.LibreHardwareMonitor),
            ("OpenHardwareMonitor", FromOpenHardwareMonitor, ThermalSource.OpenHardwareMonitor),
            ("Windows (тепловые зоны)", FromWindowsPerf, ThermalSource.WindowsZones),
            ("Windows (ACPI)", FromAcpi, ThermalSource.WindowsZones),
        };
        foreach (var (n, f, k) in all)
            if (src == ThermalSource.Auto || src == k) yield return (n, f);
    }

    /// <summary>Текст для кнопки «Проверить датчик»: что показывает каждый источник.</summary>
    public static string Diagnose()
    {
        var sb = new StringBuilder();
        foreach (var (name, read) in Sources(ThermalSource.Auto))
        {
            var v = read();
            sb.AppendLine(v == null ? $"{name}: нет данных" : $"{name}: {v.Value:0.#} °C");
        }
        sb.Append("Если значение у источника не похоже на температуру процессора, выберите другой источник или запустите программу мониторинга.");
        return sb.ToString();
    }
}

/// <summary>
/// Ограничивает число ядер, доступных процессам ffmpeg (через маску привязки к ядрам).
/// Режим Fixed — постоянный лимит. Режим Auto — по температуре с гистерезисом 5 °C:
/// выше порога ядра убираются по одному (при перегреве на 10 °C и более — по два),
/// ниже «порог − 5 °C» возвращаются по одному, между ними число ядер не меняется.
/// </summary>
public static class ThermalGuard
{
    const int Hysteresis = 5;
    static readonly object Gate = new();
    static readonly HashSet<Process> Procs = new();
    static CancellationTokenSource? _cts;
    static EncodeSettings? _s;
    static int _allowed;
    static readonly int Total = Math.Min(Environment.ProcessorCount, 64);

    public static string Status { get; private set; } = "";

    static int MaxCores(EncodeSettings s) => s.ThermalMaxCores > 0 ? Math.Min(s.ThermalMaxCores, Total) : Total;
    static int MinCores(EncodeSettings s) => Math.Clamp(s.ThermalMinCores, 1, MaxCores(s));

    public static void Start(EncodeSettings s)
    {
        Stop();
        if (!s.ThermalEnabled) return;
        _s = s.Clone();
        _allowed = MaxCores(s);
        if (s.ThermalMode == ThermalMode.Fixed)
        {
            Status = $"ядер: {_allowed} из {Total}";
            return;
        }
        Status = "температура: ожидание данных…";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => LoopAsync(ct));
    }

    public static void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        lock (Gate) Procs.Clear();
        Status = "";
    }

    public static void Register(Process p)
    {
        if (_s == null) return;
        lock (Gate) Procs.Add(p);
        Apply(p);
    }

    public static void Unregister(Process p)
    {
        lock (Gate) Procs.Remove(p);
    }

    static void Apply(Process p)
    {
        try
        {
            if (p.HasExited) return;
            long mask = 0;
            for (var i = Total - _allowed; i < Total; i++) mask |= 1L << i; // старшие ядра: младшие оставляем системе и интерфейсу
            p.ProcessorAffinity = (IntPtr)mask;
        }
        catch { }
    }

    static void ApplyAll()
    {
        Process[] list;
        lock (Gate) list = Procs.ToArray();
        foreach (var p in list) Apply(p);
    }

    static async Task LoopAsync(CancellationToken ct)
    {
        var s = _s!;
        Func<double?>? read = null;
        string name = "";
        while (!ct.IsCancellationRequested)
        {
            double? t = null;
            try
            {
                t = await Task.Run(() =>
                {
                    if (read == null)
                    {
                        foreach (var (n, f) in TemperatureProbe.Sources(s.ThermalSource))
                        {
                            if (f() != null) { read = f; name = n; break; }
                        }
                    }
                    return read?.Invoke();
                }, ct);
            }
            catch (OperationCanceledException) { return; }
            catch { }

            if (t == null)
            {
                Status = "датчик температуры не найден (ограничение не меняется)";
            }
            else
            {
                var max = MaxCores(s);
                var min = MinCores(s);
                if (t >= s.ThermalLimitC) _allowed = Math.Max(min, _allowed - (t >= s.ThermalLimitC + 10 ? 2 : 1));
                else if (t <= s.ThermalLimitC - Hysteresis) _allowed = Math.Min(max, _allowed + 1);
                Status = $"{t.Value:0} °C, ядер {_allowed} из {Total} ({name})";
                ApplyAll();
            }
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { return; }
        }
    }
}
