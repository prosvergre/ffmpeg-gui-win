using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FfmpegGui.Core;

/// <summary>Источники температуры процессора. В Windows нет универсального способа без вспомогательной программы.</summary>
public static class TemperatureProbe
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
    public const int WebPort = 8085;

    /// <summary>Встроенный веб-сервер LibreHardwareMonitor / OpenHardwareMonitor: http://127.0.0.1:8085/data.json.</summary>
    public static double? FromWebServer()
    {
        try
        {
            var json = Http.GetStringAsync($"http://127.0.0.1:{WebPort}/data.json").GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            double? max = null;
            Walk(doc.RootElement, false, false, ref max);
            return max;
        }
        catch { return null; }
    }

    static string Prop(JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
        return "";
    }

    static void Walk(JsonElement e, bool inCpu, bool inTemp, ref double? max)
    {
        if (e.ValueKind != JsonValueKind.Object) return;
        var id = Prop(e, "SensorId");
        var img = Prop(e, "ImageURL");
        var text = Prop(e, "Text");
        var val = Prop(e, "Value");

        var cpu = inCpu || id.Contains("cpu", StringComparison.OrdinalIgnoreCase) || img.Contains("cpu", StringComparison.OrdinalIgnoreCase);
        var temp = inTemp || id.Contains("/temperature/", StringComparison.OrdinalIgnoreCase) ||
                   img.Contains("temperature", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("temperature", StringComparison.OrdinalIgnoreCase) || text.Contains("температур", StringComparison.OrdinalIgnoreCase);
        if (cpu && temp && TryParseTemp(val, out var c)) max = max == null ? c : Math.Max(max.Value, c);

        foreach (var p in e.EnumerateObject())
        {
            if (!p.Name.Equals("Children", StringComparison.OrdinalIgnoreCase) || p.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var child in p.Value.EnumerateArray()) Walk(child, cpu, temp, ref max);
        }
    }

    static bool TryParseTemp(string v, out double celsius)
    {
        celsius = 0;
        var m = Regex.Match(v, @"-?\d+(?:[.,]\d+)?");
        if (!m.Success || !double.TryParse(m.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) return false;
        celsius = v.Contains("°F", StringComparison.OrdinalIgnoreCase) ? (x - 32) / 1.8 : x;
        return celsius is >= 1 and <= 130;
    }

    static double? HwMonitorWmi(string ns)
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

    public static double? FromLibreHardwareMonitorWmi() => HwMonitorWmi(@"root\LibreHardwareMonitor"); // только старые версии
    public static double? FromOpenHardwareMonitor() => HwMonitorWmi(@"root\OpenHardwareMonitor");

    /// <summary>Счётчик «Thermal Zone Information» (Кельвины). Это ACPI-зоны материнской платы: чаще всего не процессор.</summary>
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

    /// <summary>Автоопределение намеренно не использует тепловые зоны Windows: они часто показывают ~30 °C и вводят в заблуждение.</summary>
    public static IEnumerable<(string Name, Func<double?> Read)> Sources(ThermalSource src)
    {
        if (src is ThermalSource.Auto or ThermalSource.LibreHardwareMonitor)
            yield return ("веб-сервер LibreHardwareMonitor/OpenHardwareMonitor", FromWebServer);
        if (src is ThermalSource.Auto or ThermalSource.OpenHardwareMonitor)
        {
            yield return ("OpenHardwareMonitor (WMI)", FromOpenHardwareMonitor);
            yield return ("LibreHardwareMonitor (WMI)", FromLibreHardwareMonitorWmi);
        }
        if (src == ThermalSource.WindowsZones)
        {
            yield return ("Windows (тепловые зоны)", FromWindowsPerf);
            yield return ("Windows (ACPI)", FromAcpi);
        }
    }

    public static string Diagnose()
    {
        var sb = new StringBuilder();
        void Line(string name, double? v) => sb.AppendLine(v == null ? $"{name}: нет данных" : $"{name}: {v.Value:0.#} °C");
        Line($"Веб-сервер датчика (порт {WebPort})", FromWebServer());
        Line("OpenHardwareMonitor (WMI)", FromOpenHardwareMonitor());
        Line("LibreHardwareMonitor (WMI)", FromLibreHardwareMonitorWmi());
        Line("Windows (тепловые зоны), обычно не процессор", FromWindowsPerf());
        Line("Windows (ACPI)", FromAcpi());
        sb.Append("Для автоматического режима нужен источник, который показывает температуру процессора.");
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
                Status = "датчик температуры не найден: запустите LibreHardwareMonitor или OpenHardwareMonitor (ограничение не меняется)";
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
