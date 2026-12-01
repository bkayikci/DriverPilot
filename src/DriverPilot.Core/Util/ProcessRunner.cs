using System.Diagnostics;
using System.Text;

namespace DriverPilot.Core.Util;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;
}

public static class ProcessRunner
{
    static ProcessRunner()
    {
        // Console tools such as pnputil/powercfg write in the OEM code page (e.g. 857 for Turkish).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        string arguments,
        TimeSpan? timeout = null,
        CancellationToken ct = default,
        string? workingDirectory = null,
        bool killOnTimeout = true)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = ConsoleEncoding,
            StandardErrorEncoding = ConsoleEncoding,
        };
        if (workingDirectory is not null) psi.WorkingDirectory = workingDirectory;

        Log.Debug($"exec: {fileName} {arguments}");
        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromMinutes(10));
        var timedOut = false;
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            if (timedOut && !killOnTimeout)
            {
                // Vendor installers/flashers are never killed: an interrupted firmware update can brick hardware.
                Log.Warn($"{Path.GetFileName(fileName)} zaman aşımına uğradı; güvenlik için sonlandırılmadı ve arka planda çalışmaya devam ediyor.");
                lock (Orphans) Orphans.Add(proc.Id);
                return new ProcessResult(-1, stdout.ToString(), stderr.ToString(), TimedOut: true);
            }
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            if (ct.IsCancellationRequested) throw;
        }
        proc.WaitForExit();
        var result = new ProcessResult(timedOut ? -1 : proc.ExitCode, stdout.ToString(), stderr.ToString(), timedOut);
        Log.Debug($"exit {result.ExitCode} ({fileName})");
        return result;
    }

    private static Encoding ConsoleEncoding
    {
        get
        {
            try
            {
                var oem = System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
                return Encoding.GetEncoding(oem);
            }
            catch
            {
                return Encoding.UTF8;
            }
        }
    }

    private static readonly List<int> Orphans = [];

    /// <summary>True while an installer that exceeded its timeout (and was deliberately not killed) is still running.</summary>
    public static bool IsOrphanedInstallerRunning()
    {
        lock (Orphans)
        {
            Orphans.RemoveAll(pid =>
            {
                try { using var p = Process.GetProcessById(pid); return p.HasExited; }
                catch { return true; } // gone
            });
            return Orphans.Count > 0;
        }
    }

    public static string SystemTool(string exe) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);
}
