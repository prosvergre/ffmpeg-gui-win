using System.Diagnostics;
using System.Text;

namespace FfmpegGui.Core;

public static class ProcessUtil
{
    public static ProcessStartInfo CreateStartInfo(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Запускает процесс, ждёт завершения, возвращает код и вывод.</summary>
    public static async Task<(int Code, string Stdout, string Stderr)> RunAsync(
        string exe, IEnumerable<string> args, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var p = Process.Start(CreateStartInfo(exe, args)) ?? throw new InvalidOperationException("Не удалось запустить " + exe);
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout != null) cts.CancelAfter(timeout.Value);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
        return (p.ExitCode, await o, await e);
    }
}
