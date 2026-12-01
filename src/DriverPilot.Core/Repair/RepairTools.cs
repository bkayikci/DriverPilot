using System.Text;
using DriverPilot.Core.History;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Repair;

public sealed record RepairResult(bool Success, string Message, string? OutputPath = null, bool RebootRecommended = false);

public sealed record RepairStep(string File, string Arguments, TimeSpan Timeout, bool IgnoreExitCode = false);

/// <summary>
/// A well-known Windows troubleshooting action, run as a fixed sequence of system tools.
/// Nothing here takes user input as part of a command line.
/// </summary>
public sealed class RepairTool
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Category { get; init; }
    public bool RequiresAdmin { get; init; } = true;
    public string Duration { get; init; } = "Birkaç saniye";
    public bool RebootRecommended { get; init; }
    public Func<IProgress<string>?, CancellationToken, Task<RepairResult>>? Custom { get; init; }
    /// <summary>What a custom tool would do, shown in dry-run mode.</summary>
    public string? Plan { get; init; }
    public IReadOnlyList<RepairStep> Steps { get; init; } = [];

    public async Task<RepairResult> RunAsync(bool dryRun, IProgress<string>? progress = null, HistoryStore? history = null, CancellationToken ct = default)
    {
        if (dryRun)
        {
            var plan = Custom is not null ? Plan ?? Description : string.Join(" → ", Steps.Select(s => $"{Path.GetFileName(s.File)} {s.Arguments}".Trim()));
            return new RepairResult(true, $"Deneme modu: {plan}");
        }
        if (RequiresAdmin) Elevation.Require(Name);

        RepairResult result;
        if (Custom is not null)
        {
            result = await Custom(progress, ct);
        }
        else
        {
            var log = new StringBuilder();
            var ok = true;
            foreach (var step in Steps)
            {
                progress?.Report($"{Path.GetFileName(step.File)} {step.Arguments}");
                var r = await ProcessRunner.RunAsync(step.File, step.Arguments, step.Timeout, ct);
                log.AppendLine($"> {Path.GetFileName(step.File)} {step.Arguments} (kod {r.ExitCode})");
                log.AppendLine(Clean(r.StdOut));
                if (!step.IgnoreExitCode && (r.ExitCode != 0 || r.TimedOut)) { ok = false; break; }
            }
            var file = Path.Combine(AppPaths.Logs, $"onarim-{Id}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(file, log.ToString(), ct);
            result = new RepairResult(ok, ok ? "Tamamlandı." : "Bir adım başarısız oldu; ayrıntılar günlükte.", file, RebootRecommended && ok);
        }

        (history ?? new HistoryStore()).Add(new HistoryEntry
        {
            Kind = HistoryKind.Repair, Title = Name, Success = result.Success, Details = result.Message,
            RebootRequired = result.RebootRecommended,
        });
        Log.Info($"Onarım {Id}: {(result.Success ? "başarılı" : "başarısız")} — {result.Message}");
        return result;
    }

    /// <summary>sfc/dism print progress with NULs and carriage returns; keep only readable lines.</summary>
    private static string Clean(string s) =>
        string.Join(Environment.NewLine, s.Replace("\0", "").Split('\r', '\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.All(c => c is '=' or '.' or '%' or ' ' or '[' or ']' || char.IsDigit(c))));
}

public static class RepairCatalog
{
    private static string Sys(string exe) => ProcessRunner.SystemTool(exe);
    private static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static List<RepairTool> All() =>
    [
        new()
        {
            Id = "dns-flush", Name = "DNS önbelleğini temizle", Category = "Ağ",
            Description = "Web siteleri açılmıyor veya yanlış adrese gidiyorsa ilk denenecek adım.",
            Steps = [new(Sys("ipconfig.exe"), "/flushdns", TimeSpan.FromSeconds(30))],
        },
        new()
        {
            Id = "gpupdate", Name = "Grup ilkesini güncelle", Category = "IT", RequiresAdmin = false, Duration = "1 dakikaya kadar",
            Description = "Şirket ağındaki bilgisayarlarda ilkeleri hemen uygular (gpupdate /force).",
            Steps = [new(Sys("gpupdate.exe"), "/force /wait:120", TimeSpan.FromMinutes(3))],
        },
        new()
        {
            Id = "time-sync", Name = "Saati senkronize et", Category = "Sistem",
            Description = "Yanlış saat, sertifika ve oturum açma hatalarına yol açar. Windows saat hizmetini yeniden eşitler.",
            Steps =
            [
                new(Sys("net.exe"), "start w32time", TimeSpan.FromSeconds(30), IgnoreExitCode: true),
                new(Sys("w32tm.exe"), "/resync /force", TimeSpan.FromMinutes(1)),
            ],
        },
        new()
        {
            Id = "sfc", Name = "Sistem dosyalarını onar (SFC)", Category = "Sistem", Duration = "10-20 dakika",
            Description = "Bozuk Windows sistem dosyalarını tarar ve onarır. Ayrıntılar: C:\\Windows\\Logs\\CBS\\CBS.log",
            Steps = [new(Sys("sfc.exe"), "/scannow", TimeSpan.FromMinutes(60))],
        },
        new()
        {
            Id = "dism-restore", Name = "Windows görüntüsünü onar (DISM)", Category = "Sistem", Duration = "10-30 dakika",
            Description = "SFC onaramıyorsa önce bunu çalıştırın: bileşen deposunu Windows Update'ten onarır.",
            Steps = [new(Sys("dism.exe"), "/Online /Cleanup-Image /RestoreHealth", TimeSpan.FromMinutes(90))],
        },
        new()
        {
            Id = "wu-reset", Name = "Windows Update'i sıfırla", Category = "Güncelleme", Duration = "1-2 dakika", RebootRecommended = true,
            Description = "Takılan veya hata veren güncellemeler için: hizmetler durdurulur, indirme önbelleği ve catroot2 yeniden adlandırılır (silinmez), hizmetler başlatılır.",
            Custom = ResetWindowsUpdateAsync,
            Plan = "wuauserv, bits, cryptsvc, msiserver durdurulur → SoftwareDistribution ve catroot2 .old olarak yeniden adlandırılır → hizmetler başlatılır",
        },
        new()
        {
            Id = "spooler-reset", Name = "Yazıcı kuyruğunu sıfırla", Category = "Yazıcı",
            Description = "Takılan yazdırma işlerini temizler: Print Spooler durdurulur, bekleyen işler silinir, hizmet yeniden başlatılır.",
            Custom = ResetSpoolerAsync,
            Plan = @"spooler durdurulur → System32\spool\PRINTERS içindeki bekleyen işler silinir → spooler başlatılır",
        },
        new()
        {
            Id = "battery-report", Name = "Pil raporu oluştur", Category = "Donanım", RequiresAdmin = false,
            Description = "Dizüstü bilgisayarın pil kapasitesi ve kullanım geçmişi (powercfg /batteryreport).",
            Custom = BatteryReportAsync,
            Plan = "powercfg /batteryreport ile Raporlar klasörüne HTML rapor yazılır",
        },
        new()
        {
            Id = "driver-backup", Name = "Tüm sürücüleri yedekle", Category = "Sürücü", Duration = "1-5 dakika",
            Description = "Kurulu tüm üçüncü taraf sürücüleri Belgeler klasörüne dışa aktarır. Windows yeniden kurulduktan sonra tek komutla geri yüklenebilir.",
            Custom = (p, ct) => DriverBackup.ExportAllAsync(null, p, ct),
            Plan = @"pnputil /export-driver * Belgeler\DriverPilot-Surucu-Yedegi-<bilgisayar>-<tarih>",
        },
    ];

    private static async Task<RepairResult> ResetWindowsUpdateAsync(IProgress<string>? progress, CancellationToken ct)
    {
        string[] services = ["wuauserv", "bits", "cryptsvc", "msiserver"];
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var log = new StringBuilder();
        foreach (var s in services)
        {
            progress?.Report($"Durduruluyor: {s}");
            var r = await ProcessRunner.RunAsync(Sys("net.exe"), $"stop {s} /y", TimeSpan.FromMinutes(2), ct);
            log.AppendLine($"stop {s}: {r.ExitCode}");
        }
        var renamed = new List<string>();
        try
        {
            foreach (var dir in new[] { Path.Combine(Win, "SoftwareDistribution"), Path.Combine(Environment.SystemDirectory, "catroot2") })
            {
                if (!Directory.Exists(dir)) continue;
                var target = $"{dir}.old-{stamp}";
                progress?.Report($"Yeniden adlandırılıyor: {dir}");
                Directory.Move(dir, target);
                renamed.Add(target);
            }
        }
        catch (Exception ex)
        {
            log.AppendLine($"Yeniden adlandırma hatası: {ex.Message}");
        }
        finally
        {
            foreach (var s in services.Reverse())
            {
                progress?.Report($"Başlatılıyor: {s}");
                var r = await ProcessRunner.RunAsync(Sys("net.exe"), $"start {s}", TimeSpan.FromMinutes(2), CancellationToken.None);
                log.AppendLine($"start {s}: {r.ExitCode}");
            }
        }
        var file = Path.Combine(AppPaths.Logs, $"onarim-wu-reset-{stamp}.txt");
        await File.WriteAllTextAsync(file, log.ToString(), CancellationToken.None);
        return renamed.Count > 0
            ? new RepairResult(true, $"Windows Update bileşenleri sıfırlandı. Eski klasörler: {string.Join(", ", renamed)} (sorun çözülünce silebilirsiniz).", file, true)
            : new RepairResult(false, "Klasörler yeniden adlandırılamadı (kullanımda olabilir). Bilgisayarı yeniden başlatıp tekrar deneyin.", file);
    }

    private static async Task<RepairResult> ResetSpoolerAsync(IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Print Spooler durduruluyor...");
        await ProcessRunner.RunAsync(Sys("net.exe"), "stop spooler /y", TimeSpan.FromMinutes(1), ct);
        var queue = Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS");
        var deleted = 0;
        try
        {
            if (Directory.Exists(queue))
            {
                foreach (var f in Directory.EnumerateFiles(queue))
                {
                    try { File.Delete(f); deleted++; } catch { /* locked */ }
                }
            }
        }
        finally
        {
            progress?.Report("Print Spooler başlatılıyor...");
            await ProcessRunner.RunAsync(Sys("net.exe"), "start spooler", TimeSpan.FromMinutes(1), CancellationToken.None);
        }
        return new RepairResult(true, deleted == 0 ? "Kuyruk zaten boştu; hizmet yeniden başlatıldı." : $"{deleted} bekleyen iş dosyası silindi; hizmet yeniden başlatıldı.");
    }

    private static async Task<RepairResult> BatteryReportAsync(IProgress<string>? progress, CancellationToken ct)
    {
        if (Wmi.First("SELECT DeviceID FROM Win32_Battery") is null)
            return new RepairResult(false, "Bu bilgisayarda pil bulunmuyor (masaüstü).");
        var file = Path.Combine(AppPaths.Reports, $"pil-raporu-{DateTime.Now:yyyyMMdd-HHmm}.html");
        var r = await ProcessRunner.RunAsync(Sys("powercfg.exe"), $"/batteryreport /output \"{file}\"", TimeSpan.FromMinutes(1), ct);
        return r.ExitCode == 0 && File.Exists(file)
            ? new RepairResult(true, "Pil raporu oluşturuldu.", file)
            : new RepairResult(false, "Pil raporu oluşturulamadı (bu bilgisayarda pil olmayabilir).");
    }
}
