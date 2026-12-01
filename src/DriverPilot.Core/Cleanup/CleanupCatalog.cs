using DriverPilot.Core.History;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Cleanup;

public static class CleanupCatalog
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

    public static List<ICleanupTarget> All() =>
    [
        new FolderCleanupTarget("user-temp", "Kullanıcı geçici dosyaları",
            "%TEMP% klasörü. Son 24 saatte değişen dosyalar korunur.",
            () => [Path.GetTempPath()])
        { MinimumAge = TimeSpan.FromHours(24) },

        new FolderCleanupTarget("windows-temp", "Windows geçici dosyaları",
            @"C:\Windows\Temp klasörü. Son 24 saatte değişen dosyalar korunur.",
            () => [Path.Combine(Win, "Temp")])
        { MinimumAge = TimeSpan.FromHours(24), RequiresAdmin = true },

        new FolderCleanupTarget("crash-dumps", "Çökme dökümleri",
            "Uygulama ve sistem çökme dökümleri (.dmp).",
            () => [Path.Combine(Local, "CrashDumps"), Path.Combine(Win, "Minidump"), Path.Combine(Win, "LiveKernelReports")])
        { Patterns = ["*.dmp"], RequiresAdmin = false },

        new FolderCleanupTarget("wer", "Windows hata raporları",
            "Windows Hata Bildirimi arşivi ve kuyruğu.",
            () => [Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue"),
                   Path.Combine(Local, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(Local, @"Microsoft\Windows\WER\ReportQueue")])
        { RequiresAdmin = false },

        new FolderCleanupTarget("shader-cache", "Grafik gölgelendirici önbelleği",
            "DirectX, NVIDIA ve AMD shader önbellekleri. Oyunlar ilk açılışta yeniden oluşturur.",
            () => [Path.Combine(Local, "D3DSCache"), Path.Combine(Local, @"NVIDIA\DXCache"), Path.Combine(Local, @"NVIDIA\GLCache"),
                   Path.Combine(Local, @"AMD\DxCache"), Path.Combine(Local, @"AMD\DxcCache"), Path.Combine(Local, @"AMD\VkCache")])
        { MinimumAge = TimeSpan.FromDays(7) },

        new FolderCleanupTarget("thumbnails", "Küçük resim önbelleği",
            "Gezgin küçük resim önbelleği. Kullanımdaki dosyalar atlanır, Windows yeniden oluşturur.",
            () => [Path.Combine(Local, @"Microsoft\Windows\Explorer")])
        { Patterns = ["thumbcache_*.db", "iconcache_*.db"], Recursive = false, RemoveEmptyDirectories = false },

        new FolderCleanupTarget("wu-download", "Windows Update indirme önbelleği",
            "Kurulmuş güncellemelerin indirilmiş dosyaları. Windows Update hizmeti geçici olarak durdurulur.",
            () => [Path.Combine(Win, @"SoftwareDistribution\Download")])
        { RequiresAdmin = true, StopServices = ["wuauserv", "bits"], Risk = CleanupRisk.Moderate, DefaultSelected = false },

        new FolderCleanupTarget("delivery-optimization", "Teslim İyileştirme önbelleği",
            "Windows Update eşler arası paylaşım önbelleği.",
            () => [Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),
                   Path.Combine(Win, @"SoftwareDistribution\DeliveryOptimization")])
        { RequiresAdmin = true, StopServices = ["dosvc"], Risk = CleanupRisk.Moderate, DefaultSelected = false },

        new FolderCleanupTarget("driver-leftovers", "Sürücü kurulum kalıntıları",
            @"Üreticilerin bıraktığı açılmış kurulum klasörleri (C:\SWSetup, C:\DRIVERS, C:\AMD, C:\NVIDIA, C:\Intel, C:\Dell\Drivers).",
            () => [.. SafePath.KnownLeftoverRoots.Select(n => Path.Combine(SystemDrive, n)), Path.Combine(SystemDrive, @"Dell\Drivers")])
        { Risk = CleanupRisk.Advanced, DefaultSelected = false, RequiresAdmin = true },

        new FolderCleanupTarget("driverpilot-cache", "DriverPilot indirmeleri",
            "Bu uygulamanın indirdiği ve kurduğu sürücü dosyaları (yedekler korunur).",
            () => [AppPaths.Downloads])
        { MinimumAge = TimeSpan.FromDays(1) },

        new RecycleBinTarget(),
        new DriverStoreCleanupTarget(),
        new GhostDeviceCleanupTarget(),
        new ComponentStoreTarget(),
    ];

    /// <summary>Runs the selected targets and records the result in history.</summary>
    public static async Task<List<CleanupResult>> RunAsync(
        IEnumerable<ICleanupTarget> targets, bool dryRun, IProgress<string>? progress = null,
        HistoryStore? history = null, CancellationToken ct = default)
    {
        var results = new List<CleanupResult>();
        var failed = false;
        foreach (var t in targets)
        {
            progress?.Report($"{t.Name} temizleniyor...");
            try
            {
                var r = await t.CleanAsync(dryRun, ct);
                results.Add(r);
                if (r.Message?.Contains("Yönetici yetkisi", StringComparison.Ordinal) == true) failed = true;
                Log.Info($"Temizlik {t.Id}: {Format.Bytes(r.BytesFreed)}, {r.ItemsDeleted} öğe{(dryRun ? " (deneme)" : "")}");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed = true;
                Log.Error($"Temizlik hatası ({t.Id})", ex);
                results.Add(new CleanupResult(t.Id, 0, 0, 0, dryRun, ex.Message));
            }
        }
        (history ?? new HistoryStore()).Add(new HistoryEntry
        {
            Kind = HistoryKind.Cleanup,
            Title = $"Temizlik: {string.Join(", ", results.Select(r => r.TargetId))}",
            Success = !failed,
            DryRun = dryRun,
            BytesFreed = results.Sum(r => r.BytesFreed),
            Details = string.Join("; ", results.Select(r => $"{r.TargetId}={Format.Bytes(r.BytesFreed)}")),
        });
        return results;
    }
}
