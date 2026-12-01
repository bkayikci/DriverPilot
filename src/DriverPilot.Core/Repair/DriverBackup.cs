using DriverPilot.Core.Inventory;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Repair;

/// <summary>Full export / restore of third-party drivers (useful before reinstalling Windows).</summary>
public static class DriverBackup
{
    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            $"DriverPilot-Surucu-Yedegi-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}");

    public static async Task<RepairResult> ExportAllAsync(string? folder, IProgress<string>? progress, CancellationToken ct)
    {
        Elevation.Require("Sürücü yedekleme");
        folder ??= DefaultFolder();
        Directory.CreateDirectory(folder);
        progress?.Report($"Sürücüler dışa aktarılıyor: {folder}");
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemTool("pnputil.exe"), $"/export-driver * \"{folder}\"", TimeSpan.FromMinutes(20), ct);
        var count = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories).Length : 0;
        await File.WriteAllTextAsync(Path.Combine(folder, "GERI-YUKLE.txt"),
            "Bu sürücüleri geri yüklemek için yönetici komut isteminde:\r\n\r\n" +
            $"  pnputil /add-driver \"{folder}\\*.inf\" /subdirs /install\r\n\r\n" +
            "veya: dpcli restore-drivers \"<bu klasör>\"\r\n", ct);
        return count > 0
            ? new RepairResult(true, $"{count} sürücü paketi yedeklendi.", folder)
            : new RepairResult(false, $"Yedekleme başarısız (kod {r.ExitCode}).", folder);
    }

    public static async Task<RepairResult> RestoreAllAsync(string folder, CancellationToken ct)
    {
        Elevation.Require("Sürücü geri yükleme");
        if (!Directory.Exists(folder)) return new RepairResult(false, $"Klasör bulunamadı: {folder}");
        var r = await DriverStore.AddAndInstallAsync(folder, ct);
        return DriverStore.IsSuccess(r.ExitCode)
            ? new RepairResult(true, "Sürücüler geri yüklendi.", folder, r.ExitCode == 3010)
            : new RepairResult(false, $"Geri yükleme tamamlanamadı (kod {r.ExitCode}). Bazı paketler bu donanıma uymuyor olabilir.", folder);
    }
}
