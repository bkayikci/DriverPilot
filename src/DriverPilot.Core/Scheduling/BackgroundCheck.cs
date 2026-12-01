using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Models;
using DriverPilot.Core.Policy;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Scanning;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Scheduling;

public sealed record BackgroundCheckResult(int ImportantUpdates, int CriticalUpdates, long CleanableBytes, bool RebootPending,
    string? BiosNotice = null)
{
    /// <summary>Only bother the user when there is something worth acting on.</summary>
    public bool ShouldNotify => ImportantUpdates > 0 || CleanableBytes >= BackgroundCheck.CleanupNotifyThreshold || BiosNotice is not null;

    public string Message
    {
        get
        {
            var parts = new List<string>();
            if (CriticalUpdates > 0) parts.Add($"{CriticalUpdates} kritik sürücü güncellemesi");
            else if (ImportantUpdates > 0) parts.Add($"{ImportantUpdates} önerilen sürücü güncellemesi");
            if (CleanableBytes >= BackgroundCheck.CleanupNotifyThreshold) parts.Add($"{Format.Bytes(CleanableBytes)} temizlenebilir alan");
            var text = parts.Count == 0 ? "" : string.Join(", ", parts) + " bulundu.";
            if (BiosNotice is not null) text = (text + " " + BiosNotice).Trim();
            return text.Length == 0 ? "Bilgisayarınız güncel." : text;
        }
    }
}

/// <summary>
/// Quiet weekly check for home users: scans drivers and safe cleanup targets without changing anything.
/// Registered as a per-user scheduled task (no admin needed) that starts the app with --background-check.
/// </summary>
public static class BackgroundCheck
{
    public const long CleanupNotifyThreshold = 2L << 30; // 2 GB
    public static string TaskName => $"DriverPilot Haftalik Kontrol ({Environment.UserName})";

    public static async Task<BackgroundCheckResult> RunAsync(CancellationToken ct = default)
    {
        var policy = UpdatePolicy.Load();
        var scan = await new ScanService(ProviderRegistry.Default(), policy).ScanAsync(null, null, ct);
        var important = scan.Updates.Where(u => u.Severity != UpdateSeverity.Optional && u.InstallKind != InstallKind.ManualLink).ToList();

        long bytes = 0;
        foreach (var t in CleanupCatalog.All().Where(t => t.DefaultSelected && !t.RequiresAdmin && t is FolderCleanupTarget))
        {
            try { bytes += (await t.AnalyzeAsync(ct)).Bytes; } catch { /* ignore one target */ }
        }

        var result = new BackgroundCheckResult(important.Count, important.Count(u => u.Severity == UpdateSeverity.Critical), bytes,
            Health.HealthService.IsRebootPending(), BiosNoticeFor(scan.Updates));
        Log.Info($"Arka plan kontrolü: {result.Message}");
        return result;
    }

    /// <summary>One line about the motherboard BIOS: a known newer version, or an old BIOS that should be checked by hand.</summary>
    internal static string? BiosNoticeFor(IEnumerable<DriverUpdate> updates)
    {
        var bios = updates.FirstOrDefault(u => u.Category == UpdateCategory.Bios && u.Severity != UpdateSeverity.Optional);
        if (bios is null) return null;
        if (bios.NewVersion is not null) return $"Yeni BIOS sürümü var: {bios.NewVersion}.";
        var years = bios.CurrentDate is { } d ? ((DateTime.Today - d.Date).TotalDays / 365.25).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : null;
        return years is null ? "Anakart BIOS'unu kontrol edin." : $"Anakart BIOS'u {years} yıllık; güncellemeyi kontrol edin.";
    }

    /// <summary>Creates a weekly per-user task. Runs only while the user is signed in, so no password or admin is required.</summary>
    public static Task<ProcessResult> EnableAsync(string appPath, string day = "MON", string time = "12:00", CancellationToken ct = default) =>
        TaskXml.RegisterAsync(TaskName,
            TaskXml.Build("DriverPilot haftalık sürücü ve temizlik kontrolü (hiçbir şey kurmaz).", appPath, "--background-check", day, time, runAsSystem: false),
            ct);

    public static Task<ProcessResult> DisableAsync(CancellationToken ct = default) =>
        ProcessRunner.RunAsync(ProcessRunner.SystemTool("schtasks.exe"), $"/Delete /F /TN \"{TaskName}\"", TimeSpan.FromMinutes(1), ct);

    public static async Task<bool> IsEnabledAsync(CancellationToken ct = default) =>
        (await ProcessRunner.RunAsync(ProcessRunner.SystemTool("schtasks.exe"), $"/Query /TN \"{TaskName}\"", TimeSpan.FromSeconds(30), ct)).ExitCode == 0;
}
