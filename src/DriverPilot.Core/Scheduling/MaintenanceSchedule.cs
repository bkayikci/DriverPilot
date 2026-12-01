using System.Text.RegularExpressions;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Scheduling;

public sealed class ScheduleOptions
{
    /// <summary>MON, TUE, WED, THU, FRI, SAT, SUN.</summary>
    public string Day { get; init; } = "SUN";
    /// <summary>HH:mm, 24h.</summary>
    public string Time { get; init; } = "03:00";
    /// <summary>Install recommended driver updates (otherwise only scan + report).</summary>
    public bool InstallUpdates { get; init; }
    /// <summary>Run the safe cleanup targets.</summary>
    public bool Clean { get; init; } = true;
    public string? PolicyFile { get; init; }
}

/// <summary>
/// Registers a weekly Windows Task Scheduler job that runs the CLI as SYSTEM.
/// Implemented with schtasks.exe so it works on every Windows edition without extra dependencies.
/// </summary>
public static class MaintenanceSchedule
{
    public const string TaskName = @"DriverPilot\Haftalik bakim";
    private static readonly string[] ValidDays = ["MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN"];

    /// <summary>Builds the command line the task runs. A small cmd wrapper runs the steps in sequence and writes a JSON report.</summary>
    public static string BuildCommand(string cliPath, ScheduleOptions o)
    {
        var policy = o.PolicyFile is null ? "" : $" --policy \"{o.PolicyFile}\"";
        var steps = new List<string>();
        if (o.Clean) steps.Add($"\"{cliPath}\" clean --run --json{policy}");
        steps.Add(o.InstallUpdates
            ? $"\"{cliPath}\" update --all --json{policy}"
            : $"\"{cliPath}\" scan --json{policy}");
        steps.Add($"\"{cliPath}\" report --no-scan --out \"{Path.Combine(AppPathsForSystem.Reports, "son-bakim.html")}\"{policy}");
        return string.Join(" & ", steps);
    }

    public static void Validate(ScheduleOptions o)
    {
        if (!ValidDays.Contains(o.Day.ToUpperInvariant()))
            throw new ArgumentException($"Geçersiz gün: {o.Day}. Kullanılabilir: {string.Join(", ", ValidDays)}");
        if (!Regex.IsMatch(o.Time, @"^([01]\d|2[0-3]):[0-5]\d$"))
            throw new ArgumentException($"Geçersiz saat: {o.Time}. Biçim: SS:dd (ör. 03:00)");
    }

    /// <summary>
    /// The task runs as SYSTEM, so the executable (and its folder) must not be writable by standard users;
    /// otherwise anyone could replace dpcli.exe and get SYSTEM rights every week.
    /// </summary>
    public static void ValidateCliLocation(string cliPath, string? policyFile)
    {
        var full = Path.GetFullPath(cliPath);
        if (!Path.GetFileName(full).Equals("dpcli.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Zamanlanmış görev yalnızca yayınlanmış dpcli.exe ile oluşturulabilir (şu an: {Path.GetFileName(full)}).");
        string[] protectedRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ];
        if (!protectedRoots.Any(r => !string.IsNullOrEmpty(r) && full.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Güvenlik: SYSTEM olarak çalışacak görev için dpcli.exe 'Program Files' altında olmalı. Şu an: {full}. Önce C:\\Program Files\\DriverPilot\\ klasörüne kopyalayın.");
        foreach (var p in new[] { full, policyFile }.Where(p => p is not null))
        {
            if (p!.IndexOfAny(['&', '%', '"', '^', '|', '<', '>']) >= 0)
                throw new ArgumentException($"Yol, komut satırında özel anlamı olan karakter içeriyor: {p}");
        }
    }

    public static async Task<ProcessResult> InstallAsync(string cliPath, ScheduleOptions o, CancellationToken ct = default)
    {
        Validate(o);
        ValidateCliLocation(cliPath, o.PolicyFile);
        Elevation.Require("Zamanlanmış bakım görevi oluşturma");
        var command = BuildCommand(cliPath, o);
        // The steps are embedded in the task itself (no helper script on disk): a script in a user-writable folder
        // executed as SYSTEM would be a privilege-escalation risk.
        var xml = TaskXml.Build("DriverPilot haftalık bakım: temizlik, sürücü taraması/güncellemesi ve rapor.",
            ProcessRunner.SystemTool("cmd.exe"), $"/d /c \"{command}\"", o.Day.ToUpperInvariant(), o.Time, runAsSystem: true, timeLimit: "PT0S");
        var r = await TaskXml.RegisterAsync(TaskName, xml, ct);
        Log.Info($"Zamanlanmış görev oluşturma: kod {r.ExitCode} {r.StdOut.Trim()} {r.StdErr.Trim()}");
        return r;
    }

    public static async Task<ProcessResult> RemoveAsync(CancellationToken ct = default)
    {
        Elevation.Require("Zamanlanmış bakım görevini kaldırma");
        return await ProcessRunner.RunAsync(ProcessRunner.SystemTool("schtasks.exe"), $"/Delete /F /TN \"{TaskName}\"", TimeSpan.FromMinutes(1), ct);
    }

    public static async Task<string?> StatusAsync(CancellationToken ct = default)
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemTool("schtasks.exe"), $"/Query /TN \"{TaskName}\" /V /FO LIST", TimeSpan.FromMinutes(1), ct);
        return r.ExitCode == 0 ? r.StdOut.Trim() : null;
    }
}

/// <summary>Data location used by the SYSTEM-run scheduled task (ProgramData, shared by all users).</summary>
public static class AppPathsForSystem
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DriverPilot");
    public static string Reports => Path.Combine(Root, "Reports");
}
