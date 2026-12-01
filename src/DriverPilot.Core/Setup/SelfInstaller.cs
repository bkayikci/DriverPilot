using System.Diagnostics;
using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Setup;

public sealed record SetupStep(string Description, bool Done);

/// <summary>
/// Minimal built-in installer: copies the published executables to Program Files (admin-only writable, which the
/// SYSTEM maintenance task requires), adds a Start menu shortcut and an "Apps &amp; features" entry.
/// </summary>
public static class SelfInstaller
{
    public static readonly string[] Payload = ["DriverPilot.exe", "dpcli.exe", "policy.example.json"];
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DriverPilot";

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DriverPilot");
    public static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "DriverPilot.lnk");

    public static bool IsInstalled => File.Exists(Path.Combine(InstallDir, "dpcli.exe"));

    public static List<SetupStep> Install(string sourceDir, bool dryRun)
    {
        var steps = new List<SetupStep>();
        var missing = Payload.Take(2).Where(f => !File.Exists(Path.Combine(sourceDir, f))).ToList();
        if (missing.Count > 0)
            throw new FileNotFoundException($"Kurulum dosyaları bulunamadı ({string.Join(", ", missing)}). Yayınlanmış klasörden (artifacts\\win-x64) çalıştırın.");
        if (!dryRun) Elevation.Require("Kurulum");

        var sameDir = string.Equals(Path.GetFullPath(sourceDir).TrimEnd('\\'), InstallDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (!sameDir)
        {
            if (!dryRun) Directory.CreateDirectory(InstallDir);
            foreach (var f in Payload.Where(f => File.Exists(Path.Combine(sourceDir, f))))
            {
                if (!dryRun) File.Copy(Path.Combine(sourceDir, f), Path.Combine(InstallDir, f), overwrite: true);
                steps.Add(new SetupStep($"Kopyala: {f} → {InstallDir}", !dryRun));
            }
        }

        var app = Path.Combine(InstallDir, "DriverPilot.exe");
        if (!dryRun) CreateShortcut(ShortcutPath, app);
        steps.Add(new SetupStep($"Başlat menüsü kısayolu: {ShortcutPath}", !dryRun));

        if (!dryRun)
        {
            using var key = Registry.LocalMachine.CreateSubKey(UninstallKey, true);
            var version = typeof(SelfInstaller).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
            key.SetValue("DisplayName", "DriverPilot");
            key.SetValue("DisplayVersion", version);
            key.SetValue("Publisher", "DriverPilot");
            key.SetValue("InstallLocation", InstallDir);
            key.SetValue("DisplayIcon", app);
            key.SetValue("UninstallString", $"\"{Path.Combine(InstallDir, "dpcli.exe")}\" uninstall");
            key.SetValue("QuietUninstallString", $"\"{Path.Combine(InstallDir, "dpcli.exe")}\" uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(Payload.Select(f => Path.Combine(InstallDir, f)).Where(File.Exists).Sum(f => new FileInfo(f).Length) / 1024), RegistryValueKind.DWord);
        }
        steps.Add(new SetupStep("Uygulamalar ve özellikler kaydı", !dryRun));
        Log.Info($"Kurulum {(dryRun ? "(deneme) " : "")}tamamlandı: {InstallDir}");
        return steps;
    }

    public static async Task<List<SetupStep>> UninstallAsync(bool removeData, bool dryRun)
    {
        if (!dryRun) Elevation.Require("Kaldırma");
        var steps = new List<SetupStep>();

        if (!dryRun) await Scheduling.MaintenanceSchedule.RemoveAsync();
        steps.Add(new SetupStep("Haftalık bakım görevini kaldır (varsa)", !dryRun));

        if (!dryRun && File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
        steps.Add(new SetupStep("Başlat menüsü kısayolunu sil", !dryRun));

        if (!dryRun) Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        steps.Add(new SetupStep("Uygulamalar ve özellikler kaydını sil", !dryRun));

        if (removeData)
        {
            if (!dryRun && Directory.Exists(AppPaths.MachineRoot)) Directory.Delete(AppPaths.MachineRoot, recursive: true);
            steps.Add(new SetupStep($"Verileri sil: {AppPaths.MachineRoot}", !dryRun));
        }

        // The running dpcli.exe cannot delete itself: hand the folder removal to a short-lived cmd.exe.
        if (!dryRun && Directory.Exists(InstallDir))
        {
            Process.Start(new ProcessStartInfo(ProcessRunner.SystemTool("cmd.exe"),
                $"/d /c timeout /t 3 /nobreak >nul & rmdir /s /q \"{InstallDir}\"")
            { CreateNoWindow = true, UseShellExecute = false });
        }
        steps.Add(new SetupStep($"Program klasörünü sil: {InstallDir}", !dryRun));
        return steps;
    }

    private static void CreateShortcut(string lnk, string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell bulunamadı.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = target;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.IconLocation = target + ",0";
            sc.Description = "Sürücü güncelleme ve bilgisayar bakımı";
            sc.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
