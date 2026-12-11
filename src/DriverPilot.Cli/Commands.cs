using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Health;
using DriverPilot.Core.History;
using DriverPilot.Core.Install;
using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Policy;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Reports;
using DriverPilot.Core.Scanning;
using DriverPilot.Core.Tuning;
using DriverPilot.Core.Util;

namespace DriverPilot.Cli;

public static class Commands
{
    public static async Task<int> RunAsync(CliArgs a, CancellationToken ct)
    {
        Out.Json = a.Has("--json");
        if (a.Value("--home") is { } home) AppPaths.DataRoot = home;

        return a.Command?.ToLowerInvariant() switch
        {
            null or "help" or "-h" or "/?" => Help(),
            "info" => Info(),
            "devices" => Devices(a),
            "scan" => await Scan(a, ct),
            "update" => await Update(a, ct),
            "clean" => await Clean(a, ct),
            "driverstore" => await DriverStoreCmd(a, ct),
            "startup" => Startup(a),
            "tweaks" => Tweaks(a),
            "health" => await HealthCmd(ct),
            "report" => await Report(a, ct),
            "history" => History(),
            "rollback" => await Rollback(a, ct),
            "schedule" => await Schedule(a, ct),
            "repair" => await RepairCmd(a, ct),
            "restore-drivers" => await RestoreDrivers(a, ct),
            "fleet" => Fleet(a),
            "bios" => await BiosCmd(a, ct),
            "install" => await SetupCmd(a, install: true),
            "uninstall" => await SetupCmd(a, install: false),
            "version" => Version(),
            _ => Unknown(a.Command),
        };
    }

    private static int Help()
    {
        Console.WriteLine("""
            DriverPilot — sürücü güncelleme ve bakım aracı

            KULLANIM: dpcli <komut> [seçenekler]

            Bilgi
              info                         Sistem bilgisi (üretici, model, BIOS, GPU)
              devices [--problems] [--all] Aygıtlar ve kurulu sürücüler
              devices --ghosts             Bağlı olmayan eski aygıt kayıtları
              health                       Sağlık kontrolü (disk, bellek, Defender, pil, BIOS yaşı)
              report --out rapor.html      Tam makine raporu (.html veya .json)
              history                      Yapılan tüm değişikliklerin geçmişi

            Sürücüler
              scan                         Güncel sürücüleri tara
              update [--all | --id X,Y]    Sürücüleri güncelle
                  --dry-run                Hiçbir şey değiştirmeden ne yapılacağını göster
                  --allow-bios             BIOS güncellemelerine izin ver (varsayılan kapalı)
                  --no-restore-point       Geri yükleme noktası oluşturma
                  --no-backup              Mevcut sürücüleri yedekleme
                  --include-optional       İsteğe bağlı güncellemeleri de kur
              rollback <geçmiş-id>         Bir sürücü güncellemesini geri al
              driverstore [--clean]        Eski/kullanılmayan sürücü paketlerini bul (ve sil)
              bios [check <zip>]           İndirilen MSI BIOS zip'ini denetle (kaynak, anakart, sürüm)
              bios drives                  BIOS için kullanılabilecek USB bellekleri listele
              bios prepare [<zip>] --drive E:  BIOS'u USB belleğe kopyala ve doğrula (M-Flash için; kurmaz)
              bios snapshot                RAM hızı, işlemci, Secure Boot, TPM, sanallaştırma durumunu kaydet
              bios settings                BIOS güncellemesinden sonra sıfırlanan ayarları göster

            Bakım
              clean                        Temizlenebilir alanı analiz et
              clean --run [--targets a,b]  Temizle (varsayılan: güvenli hedefler)
              startup [list|disable|enable] <ad>  Başlangıç programları
              tweaks [list|apply|revert] <id>     Performans ayarları (geri alınabilir)

            IT / otomasyon
              schedule install [--day SUN] [--time 03:00] [--install-updates] [--no-clean]
                                           Haftalık bakım görevi (SYSTEM olarak) oluştur
              schedule status | remove     Görevi göster / kaldır
              repair [list | <kimlik>]     Onarım araçları (SFC, DISM, Windows Update sıfırlama, DNS, yazıcı...)
              restore-drivers <klasör>     "driver-backup" ile alınan yedeği geri yükle
              fleet <klasör> [--out f.html] Ortak klasördeki JSON raporlarından filo özeti oluştur
              install / uninstall [--purge] Program Files'a kur (Başlat menüsü, Uygulamalar kaydı) / kaldır

            Genel seçenekler
              --json                       Makine tarafından okunabilir çıktı
              --policy dosya.json          IT politika dosyası
              --verbose                    Ayrıntılı günlük

            ÇIKIŞ KODLARI
              0 başarılı/güncel · 2 güncelleme mevcut · 4 kısmi hata · 5 yönetici gerekli
              3010 yeniden başlatma gerekli · 1 hata
            """);
        return ExitCodes.Ok;
    }

    private static int Unknown(string? cmd)
    {
        Out.Error($"Bilinmeyen komut: {cmd}. 'dpcli help' yazın.");
        return ExitCodes.InvalidArguments;
    }

    private static int Version()
    {
        Console.WriteLine($"DriverPilot {typeof(Commands).Assembly.GetName().Version?.ToString(3)}");
        return ExitCodes.Ok;
    }

    private static int Info()
    {
        var s = SystemInventory.Collect();
        if (Out.Json) { Console.WriteLine(Json.Serialize(s)); return ExitCodes.Ok; }
        Out.Title(s.DisplayName);
        Out.Table(
        [
            ["Üretici", s.Manufacturer],
            ["Model", s.ProductName is null ? s.Model : $"{s.ProductName} ({s.Model})"],
            ["Tür", s.IsVirtualMachine ? "Sanal makine" : s.IsCustomBuild ? "Toplama PC" : s.IsLaptop ? "Dizüstü (OEM)" : "Masaüstü (OEM)"],
            ["Platform kimliği", s.PlatformId ?? "-"],
            ["Anakart", $"{s.BaseBoardManufacturer} {s.BaseBoardProduct}"],
            ["BIOS", $"{s.BiosVersion} ({s.BiosReleaseDate:dd.MM.yyyy})"],
            ["İşletim sistemi", $"{s.OsCaption} {s.OsDisplayVersion} (build {s.OsBuild}, {s.OsArchitecture})"],
            ["İşlemci", s.CpuName],
            ["Bellek", Format.Bytes(s.TotalMemoryBytes)],
            .. s.Gpus.Select(g => new[] { "Ekran kartı", $"{g.Name} — sürücü {g.DriverVersion} ({g.DriverDate:dd.MM.yyyy})" }),
            ["Yönetici yetkisi", Elevation.IsAdministrator ? "Evet" : "Hayır"],
        ], "Alan", "Değer");
        return ExitCodes.Ok;
    }

    private static int Devices(CliArgs a)
    {
        if (a.Has("--ghosts")) return GhostList(a).GetAwaiter().GetResult();
        var devices = DeviceInventory.Collect();
        IEnumerable<DeviceInfo> shown = a.Has("--problems") ? devices.Where(d => d.HasProblem)
            : a.Has("--all") ? devices : devices.Where(DeviceInventory.IsInteresting);
        var list = shown.ToList();
        if (Out.Json) { Console.WriteLine(Json.Serialize(list)); return ExitCodes.Ok; }
        Out.Title($"{list.Count} aygıt (toplam {devices.Count})");
        Out.Table(list.Select(d => new[]
        {
            d.ClassName ?? "", d.Name, d.DriverProvider ?? "", d.DriverVersion ?? "", d.DriverDate?.ToString("dd.MM.yyyy") ?? "",
            d.HasProblem ? d.ProblemDescription : "",
        }), "Sınıf", "Aygıt", "Sağlayıcı", "Sürüm", "Tarih", "Sorun");
        return ExitCodes.Ok;
    }

    private static async Task<int> GhostList(CliArgs a)
    {
        var ghosts = await GhostDevices.EnumerateAsync();
        if (Out.Json) { Console.WriteLine(Json.Serialize(ghosts)); return ExitCodes.Ok; }
        Out.Title($"{ghosts.Count} bağlı olmayan aygıt, {ghosts.Count(g => g.Removable)} tanesi kaldırılabilir");
        Out.Table(ghosts.Select(g => new[] { g.Removable ? "✓" : "-", g.ClassName, g.Description, g.KeepReason ?? "" }),
            "", "Sınıf", "Aygıt", "Korunma nedeni");
        Out.Line("\nKaldırmak için (yönetici): dpcli clean --run --targets ghost-devices   (--dry-run ile deneyebilirsiniz)");
        return ExitCodes.Ok;
    }

    private static UpdatePolicy LoadPolicy(CliArgs a)
    {
        var p = UpdatePolicy.Load(a.Value("--policy"));
        if (a.Has("--allow-bios")) p.AllowBios = true;
        return p;
    }

    private static async Task<(ScanService Service, ScanResult Result)> DoScan(CliArgs a, CancellationToken ct)
    {
        var policy = LoadPolicy(a);
        var service = new ScanService(ProviderRegistry.Default(), policy);
        var progress = new SyncProgress<string>(m => { if (!Out.Json) Console.Error.WriteLine($"  · {m}"); });
        var result = await service.ScanAsync(null, progress, ct);
        return (service, result);
    }

    private static async Task<int> Scan(CliArgs a, CancellationToken ct)
    {
        Out.Title("Sürücü taraması başlatılıyor...");
        var (_, r) = await DoScan(a, ct);
        if (Out.Json)
        {
            Console.WriteLine(Json.Serialize(new { r.System, r.Updates, Skipped = r.Skipped.Select(s => new { s.Update.Title, s.Reason }), r.Errors, r.ProvidersUsed }));
            return r.Updates.Count > 0 ? ExitCodes.UpdatesAvailable : ExitCodes.Ok;
        }
        Out.Line();
        Out.Line($"Sistem: {r.System.DisplayName}");
        Out.Line($"Kaynaklar: {string.Join(", ", r.ProvidersUsed)}");
        foreach (var e in r.Errors) Out.Warn($"! {e.Provider}: {e.Message}");
        Out.Line();
        if (r.Updates.Count == 0) Out.Ok("✓ Tüm sürücüler güncel.");
        else
        {
            Out.Title($"{r.Updates.Count} güncelleme bulundu:");
            Out.Table(r.Updates.Select(u => new[]
            {
                u.Id.Length > 12 ? u.Id[..12] : u.Id, SeverityText(u.Severity), u.Source, u.Category.ToString(), u.Title,
                u.CurrentVersion ?? "-", u.NewVersion is null ? "kontrol edin" : $"{u.NewVersion} {u.NewDate:dd.MM.yyyy}",
            }), "Kimlik", "Önem", "Kaynak", "Tür", "Başlık", "Mevcut", "Yeni");
            Out.Line();
            var optional = r.Updates.Count(u => u.Severity == UpdateSeverity.Optional);
            if (optional > 0)
                Out.Line($"{optional} güncelleme isteğe bağlı (çalışan sürücünün yerine geçer veya elle kurulum gerektirir). --all bunları atlar; dahil etmek için --include-optional.");
            Out.Line("Kurmak için: dpcli update --all   (önce denemek için --dry-run ekleyin)");
        }
        if (r.Skipped.Count > 0)
        {
            Out.Line();
            Out.Warn($"Politika nedeniyle atlanan {r.Skipped.Count} güncelleme:");
            foreach (var s in r.Skipped) Out.Line($"  - {s.Update.Title}: {s.Reason}");
        }
        var problems = r.ProblemDevices.ToList();
        if (problems.Count > 0)
        {
            Out.Line();
            Out.Warn($"{problems.Count} sorunlu aygıt:");
            foreach (var d in problems) Out.Line($"  - {d.Name}: {d.ProblemDescription}");
        }
        return r.Updates.Count > 0 ? ExitCodes.UpdatesAvailable : ExitCodes.Ok;
    }

    private static async Task<int> Update(CliArgs a, CancellationToken ct)
    {
        var dryRun = a.Has("--dry-run");
        if (!dryRun && !Elevation.IsAdministrator)
        {
            Out.Error("Sürücü kurmak için komutu yönetici olarak çalıştırın (veya --dry-run ile deneyin).");
            return ExitCodes.NotElevated;
        }
        var policy = LoadPolicy(a);
        var context = ScanService.CreateContext(policy);
        var service = new ScanService(ProviderRegistry.Default(), policy);
        Out.Title("Taranıyor...");
        var scan = await service.ScanAsync(context, null, ct);

        var ids = a.List("--id");
        if (ids.Count == 0 && !a.Has("--all"))
        {
            Out.Error("Hangi güncellemelerin kurulacağını belirtin: --all veya --id <kimlik>.");
            return ExitCodes.InvalidArguments;
        }

        List<DriverUpdate> selected;
        if (ids.Count > 0)
        {
            // Exact ID, or a prefix that matches exactly one update (scan shows 12-character prefixes).
            selected = [];
            foreach (var id in ids)
            {
                var exact = scan.Updates.Where(u => u.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
                var matches = exact.Count > 0 ? exact : scan.Updates.Where(u => u.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0) { Out.Error($"Güncelleme bulunamadı: {id}"); return ExitCodes.InvalidArguments; }
                if (matches.Count > 1) { Out.Error($"'{id}' birden fazla güncellemeyle eşleşiyor; daha uzun kimlik kullanın."); return ExitCodes.InvalidArguments; }
                selected.Add(matches[0]);
            }
        }
        else
        {
            selected = scan.Updates.Where(u => a.Has("--include-optional") || u.Severity != UpdateSeverity.Optional).ToList();
        }
        var manual = selected.Where(u => u.InstallKind == InstallKind.ManualLink).ToList();
        foreach (var m in manual) Out.Warn($"Elle kurulum gerekir (atlandı): {m.Title} — {m.InfoUrl}");
        selected = selected.Except(manual).Distinct().ToList();
        if (selected.Count == 0)
        {
            Out.Ok("Kurulacak güncelleme yok.");
            if (Out.Json) Console.WriteLine(Json.Serialize(new { installed = 0 }));
            return ExitCodes.Ok;
        }

        Out.Title($"{selected.Count} güncelleme {(dryRun ? "(DENEME MODU) " : "")}kuruluyor...");
        var engine = new InstallEngine(service.Providers);
        var progress = new SyncProgress<InstallProgress>(p =>
        {
            if (Out.Json) return;
            var mark = p.Outcome is { } o ? (o.Success ? "✓ " : "✗ ") : "";
            Console.WriteLine($"  [{(p.Index > 0 ? $"{p.Index}/{p.Total}" : "-")}] {p.Update.Title}: {mark}{p.Message}");
        });
        var report = await engine.InstallAsync(selected, context, new InstallOptions
        {
            DryRun = dryRun,
            CreateRestorePoint = policy.CreateRestorePoint && !a.Has("--no-restore-point"),
            BackupDrivers = policy.BackupDrivers && !a.Has("--no-backup"),
            AllowBios = policy.AllowBios,
        }, progress, ct);

        if (Out.Json)
        {
            Console.WriteLine(Json.Serialize(new
            {
                report.DryRun, RestorePoint = report.RestorePoint?.Message, report.Succeeded, report.Failed, report.RebootRequired,
                Outcomes = report.Outcomes.Select(o => new { o.Update.Title, o.Update.Source, o.Success, o.RebootRequired, o.Message, o.BackupPath }),
            }));
        }
        else
        {
            Out.Line();
            if (report.RestorePoint is { } rp) Out.Line($"Geri yükleme noktası: {rp.Message}");
            Out.Line($"Başarılı: {report.Succeeded}  Başarısız: {report.Failed}");
            foreach (var o in report.Outcomes.Where(o => !o.Success)) Out.Warn($"  ✗ {o.Update.Title}: {o.Message}");
            if (report.RebootRequired) Out.Warn("Değişikliklerin tamamlanması için bilgisayarı yeniden başlatın.");
        }
        if (report.Failed > 0) return report.Succeeded > 0 ? ExitCodes.PartialFailure : ExitCodes.Error;
        return report.RebootRequired && !dryRun ? ExitCodes.RebootRequired : ExitCodes.Ok;
    }

    private static async Task<int> Clean(CliArgs a, CancellationToken ct)
    {
        var all = CleanupCatalog.All();
        var requested = a.List("--targets");
        var targets = requested.Count > 0
            ? all.Where(t => requested.Contains(t.Id, StringComparer.OrdinalIgnoreCase)).ToList()
            : all.Where(t => t.DefaultSelected && (!t.RequiresAdmin || Elevation.IsAdministrator)).ToList();
        var unknown = requested.Where(r => !all.Any(t => t.Id.Equals(r, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0) { Out.Error($"Bilinmeyen temizlik hedefi: {string.Join(", ", unknown)}. Liste için: dpcli clean"); return ExitCodes.InvalidArguments; }

        if (!a.Has("--run"))
        {
            Out.Title("Temizlenebilir alan analizi");
            var rows = new List<(ICleanupTarget T, CleanupAnalysis A)>();
            foreach (var t in all)
            {
                if (t is ComponentStoreTarget) { rows.Add((t, new CleanupAnalysis(t.Id, 0, 0, "-"))); continue; }
                if (t is DriverStoreCleanupTarget) continue; // has its own command
                rows.Add((t, await t.AnalyzeAsync(ct)));
            }
            if (Out.Json) { Console.WriteLine(Json.Serialize(rows.Select(r => new { r.T.Id, r.T.Name, r.T.Risk, r.T.DefaultSelected, r.T.RequiresAdmin, r.A.Bytes, r.A.Items }))); return ExitCodes.Ok; }
            Out.Table(rows.Select(r => new[]
            {
                r.T.Id, r.T.Name, Format.Bytes(r.A.Bytes), r.A.Items.ToString(), RiskText(r.T.Risk),
                (r.T.DefaultSelected ? "hızlı temizlik" : "") + (r.T.RequiresAdmin ? " · yönetici" : ""),
            }), "Kimlik", "Hedef", "Boyut", "Dosya", "Risk", "Not");
            Out.Line();
            Out.Line($"Hızlı temizlikte silinecek: {Format.Bytes(rows.Where(r => r.T.DefaultSelected).Sum(r => r.A.Bytes))}");
            Out.Line("Temizlemek için: dpcli clean --run   (belirli hedefler: --targets user-temp,shader-cache)");
            return ExitCodes.Ok;
        }

        var dryRun = a.Has("--dry-run");
        Out.Title($"Temizlik {(dryRun ? "(DENEME MODU) " : "")}başlıyor: {string.Join(", ", targets.Select(t => t.Id))}");
        var results = await CleanupCatalog.RunAsync(targets, dryRun,
            new SyncProgress<string>(m => { if (!Out.Json) Console.WriteLine($"  · {m}"); }), ct: ct);
        if (Out.Json) { Console.WriteLine(Json.Serialize(results)); return CleanExitCode(results); }
        Out.Table(results.Select(r => new[] { r.TargetId, Format.Bytes(r.BytesFreed), r.ItemsDeleted.ToString(), r.ItemsSkipped.ToString(), r.Message ?? "" }),
            "Hedef", "Boşalan", "Silinen", "Atlanan", "Not");
        Out.Ok($"Toplam {(dryRun ? "boşaltılabilecek" : "boşaltılan")} alan: {Format.Bytes(results.Sum(r => r.BytesFreed))}");
        return CleanExitCode(results);
    }

    /// <summary>Refused targets (no admin) and failures must not look like success to scripts.</summary>
    private static int CleanExitCode(List<CleanupResult> results) =>
        results.Any(r => r.Message?.Contains("Yönetici yetkisi") == true) ? ExitCodes.NotElevated : ExitCodes.Ok;

    public static string SeverityText(UpdateSeverity s) => s switch
    {
        UpdateSeverity.Critical => "Kritik",
        UpdateSeverity.Recommended => "Önerilen",
        _ => "İsteğe bağlı",
    };

    private static string RiskText(CleanupRisk r) => r switch
    {
        CleanupRisk.Safe => "Güvenli",
        CleanupRisk.Moderate => "Orta",
        CleanupRisk.Advanced => "İleri",
        _ => r.ToString(),
    };

    private static async Task<int> DriverStoreCmd(CliArgs a, CancellationToken ct)
    {
        var target = new DriverStoreCleanupTarget();
        var analysis = await target.AnalyzeAsync(ct);
        var obsolete = target.LastAnalysis;
        if (Out.Json && !a.Has("--clean"))
        {
            Console.WriteLine(Json.Serialize(obsolete.Select(o => new { o.Package.PublishedName, o.Package.OriginalName, o.Package.Provider, Version = o.Package.Version.ToString(), o.Package.Date, ReplacedBy = o.Newer.PublishedName, o.Reason })));
            return ExitCodes.Ok;
        }
        Out.Title($"DriverStore: {analysis.Note}; {obsolete.Count} eski paket (~{Format.Bytes(analysis.Bytes)})");
        Out.Table(obsolete.Select(o => new[]
        {
            o.Package.PublishedName, o.Package.OriginalName, o.Package.Provider, o.Package.Version.ToString(),
            o.Package.Date?.ToString("dd.MM.yyyy") ?? "", $"→ {o.Newer.PublishedName} {o.Newer.Version}",
        }), "Paket", "INF", "Sağlayıcı", "Sürüm", "Tarih", "Yerine geçen");
        if (!a.Has("--clean"))
        {
            if (obsolete.Count > 0) Out.Line("\nSilmek için: dpcli driverstore --clean   (yönetici gerekir; --dry-run ile deneyebilirsiniz)");
            return ExitCodes.Ok;
        }
        var dryRun = a.Has("--dry-run");
        if (!dryRun && !Elevation.IsAdministrator) { Out.Error("Sürücü paketlerini silmek için yönetici yetkisi gerekir (--dry-run ile deneyebilirsiniz)."); return ExitCodes.NotElevated; }
        var r = await target.CleanAsync(dryRun, ct);
        new HistoryStore().Add(new HistoryEntry
        {
            Kind = HistoryKind.DriverStoreCleanup, Title = $"{r.ItemsDeleted} eski sürücü paketi silindi", Success = r.ItemsSkipped == 0,
            DryRun = dryRun, BytesFreed = r.BytesFreed, Details = r.Message,
        });
        Out.Ok($"{(dryRun ? "Silinecekti" : "Silindi")}: {r.ItemsDeleted}, atlanan: {r.ItemsSkipped}, alan: {Format.Bytes(r.BytesFreed)}");
        if (r.Message is not null) Out.Warn(r.Message);
        return r.ItemsSkipped > 0 ? ExitCodes.PartialFailure : ExitCodes.Ok;
    }

    private static int Startup(CliArgs a)
    {
        var items = StartupManager.List();
        var sub = a.Sub?.ToLowerInvariant() ?? "list";
        if (sub == "list")
        {
            if (Out.Json) { Console.WriteLine(Json.Serialize(items)); return ExitCodes.Ok; }
            Out.Title($"{items.Count(i => i.Enabled)} / {items.Count} başlangıç programı etkin");
            Out.Table(items.Select(i => new[] { i.Enabled ? "✓" : "✗", i.Name, i.LocationText, i.ExecutablePath ?? i.Command }),
                "", "Ad", "Konum", "Komut");
            return ExitCodes.Ok;
        }
        if (sub is not ("enable" or "disable")) { Out.Error($"Bilinmeyen alt komut: {sub}. Kullanım: dpcli startup [list|enable|disable] <ad>"); return ExitCodes.InvalidArguments; }
        var name = a.Arg(2);
        var item = items.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (item is null) { Out.Error($"Başlangıç öğesi bulunamadı: {name}"); return ExitCodes.InvalidArguments; }
        var enable = sub == "enable";
        StartupManager.SetEnabled(item, enable);
        new HistoryStore().Add(new HistoryEntry { Kind = HistoryKind.StartupChange, Title = $"{item.Name} {(enable ? "etkinleştirildi" : "devre dışı")}", Success = true });
        Out.Ok($"{item.Name} {(enable ? "etkinleştirildi" : "devre dışı bırakıldı")}.");
        return ExitCodes.Ok;
    }

    private static int Tweaks(CliArgs a)
    {
        var tweaks = TweakCatalog.All();
        var sub = a.Sub?.ToLowerInvariant() ?? "list";
        if (sub == "list")
        {
            var rows = tweaks.Select(t => new { t.Id, t.Name, t.Category, t.Description, Available = t.IsAvailable, Applied = t.IsAvailable && t.IsApplied(), t.RequiresAdmin, t.EffectNote }).ToList();
            if (Out.Json) { Console.WriteLine(Json.Serialize(rows)); return ExitCodes.Ok; }
            Out.Table(rows.Select(r => new[] { r.Applied ? "✓" : r.Available ? "·" : "-", r.Id, r.Name, r.Category, r.RequiresAdmin ? "yönetici" : "" }),
                "", "Kimlik", "Ayar", "Kategori", "");
            Out.Line("\nUygulamak: dpcli tweaks apply <kimlik>   Geri almak: dpcli tweaks revert <kimlik>");
            return ExitCodes.Ok;
        }
        if (sub is not ("apply" or "revert")) { Out.Error($"Bilinmeyen alt komut: {sub}. Kullanım: dpcli tweaks [list|apply|revert] <kimlik>"); return ExitCodes.InvalidArguments; }
        var t = tweaks.FirstOrDefault(x => x.Id.Equals(a.Arg(2), StringComparison.OrdinalIgnoreCase));
        if (t is null) { Out.Error($"Ayar bulunamadı: {a.Arg(2)}"); return ExitCodes.InvalidArguments; }
        if (sub == "apply") TweakCatalog.Apply(t); else TweakCatalog.Revert(t);
        Out.Ok($"{t.Name}: {(sub == "apply" ? "uygulandı" : "geri alındı")}. {t.EffectNote}");
        return ExitCodes.Ok;
    }

    private static async Task<int> HealthCmd(CancellationToken ct)
    {
        var system = SystemInventory.Collect();
        var devices = DeviceInventory.Collect();
        var wuTask = WindowsUpdateStatus.QueryAsync(ct);
        var checks = await HealthService.CollectAsync(system, devices, ct);
        checks.Add(WindowsUpdateStatus.ToCheck(await wuTask));
        checks = checks.OrderByDescending(c => c.Status).ToList();
        if (Out.Json) { Console.WriteLine(Json.Serialize(checks)); return ExitCodes.Ok; }
        Out.Title($"Sağlık kontrolü — {system.DisplayName}");
        foreach (var c in checks)
        {
            var color = c.Status switch
            {
                HealthStatus.Critical => ConsoleColor.Red,
                HealthStatus.Warning => ConsoleColor.Yellow,
                HealthStatus.Info => ConsoleColor.Cyan,
                _ => ConsoleColor.Green,
            };
            Out.Color($"  [{MachineReport.StatusText(c.Status),-6}] {c.Title}: {c.Message}", color);
            if (c.Recommendation is not null) Out.Line($"           → {c.Recommendation}");
        }
        return checks.Any(c => c.Status == HealthStatus.Critical) ? ExitCodes.PartialFailure : ExitCodes.Ok;
    }

    private static async Task<int> Report(CliArgs a, CancellationToken ct)
    {
        var outPath = a.Value("--out") ?? Path.Combine(AppPaths.Reports, $"{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}.html");
        var skipScan = a.Has("--no-scan");
        Out.Title("Rapor hazırlanıyor...");
        var policy = LoadPolicy(a);
        var context = ScanService.CreateContext(policy);
        ScanResult? scan = null;
        if (!skipScan) scan = await new ScanService(ProviderRegistry.Default(), policy).ScanAsync(context, null, ct);
        var health = await HealthService.CollectAsync(context.System, context.Devices, ct);
        var cleanup = new List<CleanupAnalysis>();
        foreach (var t in CleanupCatalog.All().Where(t => t is FolderCleanupTarget or RecycleBinTarget))
            cleanup.Add(await t.AnalyzeAsync(ct));

        var report = new MachineReport
        {
            System = context.System,
            DeviceCount = context.Devices.Count,
            Updates = scan?.Updates ?? [],
            SkippedUpdates = scan?.Skipped ?? [],
            ProviderErrors = scan?.Errors ?? [],
            Health = health,
            Cleanup = cleanup,
            ProblemDevices = context.Devices.Where(d => d.HasProblem).ToList(),
        };
        var json = outPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        await File.WriteAllTextAsync(outPath, json ? report.ToJson() : report.ToHtml(), ct);
        if (Out.Json) Console.WriteLine(Json.Serialize(new { path = Path.GetFullPath(outPath) }));
        else Out.Ok($"Rapor kaydedildi: {Path.GetFullPath(outPath)}");
        return ExitCodes.Ok;
    }

    private static int History()
    {
        var entries = new HistoryStore().Load();
        if (Out.Json) { Console.WriteLine(Json.Serialize(entries)); return ExitCodes.Ok; }
        Out.Title($"{entries.Count} kayıt");
        Out.Table(entries.Take(50).Select(e => new[]
        {
            e.Id, e.Time.ToString("dd.MM.yyyy HH:mm"), e.KindText, e.Title,
            e.ResultText, e.CanRollback ? "geri alınabilir" : "",
        }), "Kimlik", "Zaman", "Tür", "Başlık", "Sonuç", "");
        return ExitCodes.Ok;
    }

    private static async Task<int> SetupCmd(CliArgs a, bool install)
    {
        var dryRun = a.Has("--dry-run");
        if (!dryRun && !Elevation.IsAdministrator)
        {
            // "Apps & features" runs the UninstallString unelevated: ask for elevation (UAC) instead of failing silently.
            if (Environment.ProcessPath is not { } self) return ExitCodes.NotElevated;
            var relaunchArgs = string.Join(' ', Environment.GetCommandLineArgs().Skip(1).Select(x => x.Contains(' ') ? $"\"{x}\"" : x));
            try
            {
                using var elevated = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(self, relaunchArgs) { UseShellExecute = true, Verb = "runas" });
                if (elevated is null) return ExitCodes.NotElevated;
                await elevated.WaitForExitAsync();
                return elevated.ExitCode;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Out.Error("Yönetici onayı verilmedi; işlem yapılmadı.");
                return ExitCodes.Cancelled;
            }
        }
        var steps = install
            ? DriverPilot.Core.Setup.SelfInstaller.Install(AppContext.BaseDirectory, dryRun)
            : await DriverPilot.Core.Setup.SelfInstaller.UninstallAsync(a.Has("--purge"), dryRun);
        if (Out.Json) { Console.WriteLine(Json.Serialize(steps)); return ExitCodes.Ok; }
        foreach (var s in steps) Out.Line($"  {(s.Done ? "✓" : "·")} {s.Description}");
        if (dryRun) Out.Line("Deneme modu: hiçbir şey değiştirilmedi.");
        else Out.Ok(install ? $"DriverPilot kuruldu: {DriverPilot.Core.Setup.SelfInstaller.InstallDir}" : "DriverPilot kaldırıldı.");
        return ExitCodes.Ok;
    }

    private static int Fleet(CliArgs a)
    {
        var folder = a.Sub;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) { Out.Error("Kullanım: dpcli fleet <JSON raporlarının bulunduğu klasör> [--out filo.html]"); return ExitCodes.InvalidArguments; }
        var (rows, errors) = FleetReport.Load(folder);
        if (Out.Json) { Console.WriteLine(Json.Serialize(new { rows, errors })); return ExitCodes.Ok; }
        var outPath = Path.GetFullPath(a.Value("--out") ?? Path.Combine(folder, "filo-ozeti.html"));
        File.WriteAllText(outPath, FleetReport.ToHtml(rows, errors, Path.GetFullPath(folder)));
        Out.Title($"{rows.Count} bilgisayar");
        Out.Table(rows.Select(r => new[] { r.Computer, r.Model, r.ImportantUpdates.ToString(), r.Critical.ToString(), r.Warnings.ToString(), r.ReportTime.ToString("dd.MM.yyyy") }), "Bilgisayar", "Model", "Önerilen", "Kritik", "Uyarı", "Rapor");
        foreach (var e in errors) Out.Warn($"! {e}");
        Out.Ok($"Filo özeti: {outPath}");
        return ExitCodes.Ok;
    }

    private static async Task<int> RepairCmd(CliArgs a, CancellationToken ct)
    {
        var tools = DriverPilot.Core.Repair.RepairCatalog.All();
        var id = a.Sub;
        if (id is null || id == "list")
        {
            if (Out.Json) { Console.WriteLine(Json.Serialize(tools.Select(t => new { t.Id, t.Name, t.Category, t.Description, t.RequiresAdmin, t.Duration }))); return ExitCodes.Ok; }
            Out.Table(tools.Select(t => new[] { t.Id, t.Name, t.Category, t.Duration, t.RequiresAdmin ? "yönetici" : "" }), "Kimlik", "Araç", "Kategori", "Süre", "");
            Out.Line();
            Out.Line("Çalıştırmak için: dpcli repair <kimlik>   (--dry-run ile deneyebilirsiniz)");
            return ExitCodes.Ok;
        }
        var tool = tools.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (tool is null) { Out.Error($"Onarım aracı bulunamadı: {id}"); return ExitCodes.InvalidArguments; }
        Out.Title($"{tool.Name} ({tool.Duration})");
        var r = await tool.RunAsync(a.Has("--dry-run"), new SyncProgress<string>(m => Out.Line($"  · {m}")), ct: ct);
        if (Out.Json) Console.WriteLine(Json.Serialize(r));
        else if (r.Success) Out.Ok(r.Message); else Out.Error(r.Message);
        if (r.OutputPath is not null) Out.Line($"Çıktı: {r.OutputPath}");
        if (r.RebootRecommended) Out.Warn("Bilgisayarı yeniden başlatmanız önerilir.");
        return r.Success ? (r.RebootRecommended ? ExitCodes.RebootRequired : ExitCodes.Ok) : ExitCodes.Error;
    }

    private static async Task<int> BiosCmd(CliArgs a, CancellationToken ct)
    {
        var sub = a.Sub?.ToLowerInvariant();
        if (sub == "drives")
        {
            var drives = DriverPilot.Core.Bios.MsiBiosPackage.ListUsbDrives();
            if (Out.Json) { Console.WriteLine(Json.Serialize(drives)); return ExitCodes.Ok; }
            if (drives.Count == 0) { Out.Warn("Takılı USB bellek yok."); return ExitCodes.Ok; }
            Out.Table(drives.Select(d => new[] { d.Root, d.Label, d.FileSystem, Format.Bytes(d.FreeBytes), d.IsFat32 ? "uygun" : "FAT32 değil" }),
                "Sürücü", "Etiket", "Dosya sistemi", "Boş", "M-Flash");
            return ExitCodes.Ok;
        }
        if (sub is not (null or "check" or "prepare" or "settings" or "snapshot"))
        {
            Out.Error("Kullanım: dpcli bios [check <zip>] | drives | prepare [<zip>] --drive E: | settings | snapshot");
            return ExitCodes.InvalidArguments;
        }

        var system = SystemInventory.Collect();
        if (sub is "settings" or "snapshot") return BiosSettingsCmd(system, save: sub == "snapshot");
        var zip = a.Arg(2) ?? DriverPilot.Core.Bios.MsiBiosPackage.FindCandidates(system).FirstOrDefault();
        if (zip is null)
        {
            Out.Error($"BIOS zip'i bulunamadı. MSI destek sayfasından indirip yolunu verin: dpcli bios check <dosya.zip>");
            return ExitCodes.InvalidArguments;
        }
        var info = DriverPilot.Core.Bios.MsiBiosPackage.Inspect(Path.GetFullPath(zip), system);
        if (Out.Json && sub != "prepare") { Console.WriteLine(Json.Serialize(info)); return info.CanPrepare ? ExitCodes.Ok : ExitCodes.Error; }

        Out.Title($"{Path.GetFileName(info.ZipPath)} — {system.BaseBoardProduct} (kurulu BIOS {system.BiosVersion})");
        foreach (var c in info.Checks)
        {
            var line = $"  {(c.Level switch { DriverPilot.Core.Bios.BiosCheckLevel.Ok => "✓", DriverPilot.Core.Bios.BiosCheckLevel.Warning => "!", _ => "✗" })} {c.Title}: {c.Detail}";
            if (c.Level == DriverPilot.Core.Bios.BiosCheckLevel.Ok) Out.Ok(line);
            else if (c.Level == DriverPilot.Core.Bios.BiosCheckLevel.Warning) Out.Warn(line);
            else Out.Color(line, ConsoleColor.Red);
        }
        if (info.ReleaseNotes is { } notes) { Out.Line(); Out.Line(notes); }
        if (!info.CanPrepare) { Out.Error("\nBu paket USB'ye hazırlanmaz."); return ExitCodes.Error; }
        if (sub != "prepare")
        {
            Out.Line($"\nUSB'ye hazırlamak için: dpcli bios prepare \"{info.ZipPath}\" --drive E:   (bellekler: dpcli bios drives)");
            return ExitCodes.Ok;
        }

        var letter = a.Value("--drive")?.TrimEnd('\\', ':').ToUpperInvariant();
        var drive = DriverPilot.Core.Bios.MsiBiosPackage.ListUsbDrives()
            .FirstOrDefault(d => letter is not null && d.Root.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase));
        if (drive is null)
        {
            Out.Error(letter is null ? "Hedef USB belleği belirtin: --drive E:" : $"{letter}: takılı bir USB bellek değil. Bellekler: dpcli bios drives");
            return ExitCodes.InvalidArguments;
        }
        if (DriverPilot.Core.Bios.MsiBiosPackage.ValidateDrive(drive, info.ImageSize) is { } problem) { Out.Error(problem); return ExitCodes.Error; }

        var r = await DriverPilot.Core.Bios.MsiBiosPackage.CopyImageAsync(info, drive.Root, ct);
        if (Out.Json) Console.WriteLine(Json.Serialize(r));
        if (!r.Success) { Out.Error(r.Message); return ExitCodes.Error; }
        Out.Ok(r.Message);
        var snapshot = DriverPilot.Core.Bios.BiosSettings.CaptureAndSave(system, $"BIOS {info.Version} USB'ye hazırlandı");
        Out.Line($"\nGüncellemeden önceki ayarlarınız kaydedildi: {DriverPilot.Core.Bios.BiosSettings.Describe(snapshot)}");
        Out.Line("Güncelleme bunları varsayılana döndürür; sonra 'dpcli bios settings' neyi yeniden ayarlamanız gerektiğini gösterir.");
        Out.Line("\nBIOS'u güncellemek için:");
        var steps = DriverPilot.Core.Bios.MsiBiosPackage.MFlashSteps(info.ImageEntry!);
        for (var i = 0; i < steps.Count; i++) Out.Line($"  {i + 1}. {steps[i]}");
        return ExitCodes.Ok;
    }

    private static int BiosSettingsCmd(SystemInfo system, bool save)
    {
        var saved = DriverPilot.Core.Bios.BiosSettings.Load();
        var before = DriverPilot.Core.Bios.BiosSettings.BeforeUpdate(saved, system.BiosVersion);
        var now = save
            ? DriverPilot.Core.Bios.BiosSettings.CaptureAndSave(system, "elle kaydedildi (dpcli bios snapshot)")
            : DriverPilot.Core.Bios.BiosSettings.Capture(system, null);
        IReadOnlyList<DriverPilot.Core.Bios.BiosSettingChange> changes = before is null ? [] : DriverPilot.Core.Bios.BiosSettings.Compare(before, now);
        if (Out.Json)
        {
            Console.WriteLine(Json.Serialize(new { current = now, beforeUpdate = before, changes }));
            return changes.Any(c => c.Important) ? ExitCodes.UpdatesAvailable : ExitCodes.Ok;
        }
        Out.Title($"BIOS {system.BiosVersion} — şu anki ayarlar");
        Out.Line($"  {DriverPilot.Core.Bios.BiosSettings.Describe(now)}");
        if (save) Out.Ok("  Kaydedildi. Bir sonraki BIOS güncellemesinden sonra bununla karşılaştırılır.");
        if (before is null)
        {
            if (!save)
                Out.Line(saved.Count == 0
                    ? "\nKayıtlı ayar yok. BIOS'u güncellemeden önce 'dpcli bios snapshot' çalıştırın (BIOS yardımcısı bunu USB'yi hazırlarken kendiliğinden yapar)."
                    : $"\nSon kayıt ({saved[0].Time:dd.MM.yyyy HH:mm}) bu BIOS sürümünde alınmış; karşılaştırılacak güncelleme yok.");
            return ExitCodes.Ok;
        }
        Out.Line($"\nGüncellemeden önce ({before.Time:dd.MM.yyyy HH:mm}, BIOS {before.BiosVersion}): {DriverPilot.Core.Bios.BiosSettings.Describe(before)}");
        if (changes.Count == 0) { Out.Ok("Güncellemeden önceki ayarların hepsi yerinde."); return ExitCodes.Ok; }
        Out.Warn("\nBIOS güncellemesi şu ayarları sıfırlamış:");
        foreach (var c in changes)
        {
            Out.Warn($"  • {c.Setting}: {c.Before} → {c.After}");
            Out.Line($"    {c.Hint}");
        }
        return changes.Any(c => c.Important) ? ExitCodes.UpdatesAvailable : ExitCodes.Ok;
    }

    private static async Task<int> RestoreDrivers(CliArgs a, CancellationToken ct)
    {
        var folder = a.Sub;
        if (string.IsNullOrWhiteSpace(folder)) { Out.Error("Kullanım: dpcli restore-drivers <yedek klasörü>"); return ExitCodes.InvalidArguments; }
        var r = await DriverPilot.Core.Repair.DriverBackup.RestoreAllAsync(Path.GetFullPath(folder), ct);
        if (r.Success) Out.Ok(r.Message); else Out.Error(r.Message);
        return r.Success ? (r.RebootRecommended ? ExitCodes.RebootRequired : ExitCodes.Ok) : ExitCodes.Error;
    }

    private static async Task<int> Schedule(CliArgs a, CancellationToken ct)
    {
        switch (a.Sub?.ToLowerInvariant() ?? "status")
        {
            case "install":
            {
                var cli = Environment.ProcessPath ?? "dpcli.exe";
                var options = new DriverPilot.Core.Scheduling.ScheduleOptions
                {
                    Day = a.Value("--day") ?? "SUN",
                    Time = a.Value("--time") ?? "03:00",
                    InstallUpdates = a.Has("--install-updates"),
                    Clean = !a.Has("--no-clean"),
                    PolicyFile = a.Value("--policy") is { } p ? Path.GetFullPath(p) : null,
                };
                if (a.Has("--dry-run"))
                {
                    DriverPilot.Core.Scheduling.MaintenanceSchedule.Validate(options);
                    try { DriverPilot.Core.Scheduling.MaintenanceSchedule.ValidateCliLocation(cli, options.PolicyFile); }
                    catch (ArgumentException ex) { Out.Warn($"Uyarı: {ex.Message}"); }
                    Out.Line("Deneme modu. Görev şu komutları çalıştıracaktı:");
                    foreach (var step in DriverPilot.Core.Scheduling.MaintenanceSchedule.BuildCommand(cli, options).Split(" & "))
                        Out.Line($"  {step}");
                    Out.Line($"Zaman: her {options.Day} {options.Time}, SYSTEM hesabı, en yüksek yetki.");
                    return ExitCodes.Ok;
                }
                var r = await DriverPilot.Core.Scheduling.MaintenanceSchedule.InstallAsync(cli, options, ct);
                if (r.ExitCode == 0) { Out.Ok($"Haftalık bakım görevi oluşturuldu: her {options.Day} {options.Time}."); return ExitCodes.Ok; }
                Out.Error($"Görev oluşturulamadı: {r.StdErr}{r.StdOut}");
                return ExitCodes.Error;
            }
            case "remove":
            {
                var r = await DriverPilot.Core.Scheduling.MaintenanceSchedule.RemoveAsync(ct);
                if (r.ExitCode == 0) Out.Ok("Bakım görevi kaldırıldı."); else Out.Error(r.StdErr + r.StdOut);
                return r.ExitCode == 0 ? ExitCodes.Ok : ExitCodes.Error;
            }
            default:
            {
                var status = await DriverPilot.Core.Scheduling.MaintenanceSchedule.StatusAsync(ct);
                Out.Line(status ?? "Zamanlanmış bakım görevi yok. Oluşturmak için: dpcli schedule install");
                return ExitCodes.Ok;
            }
        }
    }

    private static async Task<int> Rollback(CliArgs a, CancellationToken ct)
    {
        var id = a.Sub;
        var entry = new HistoryStore().Load().FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (entry is null) { Out.Error($"Geçmiş kaydı bulunamadı: {id}"); return ExitCodes.InvalidArguments; }
        var engine = new InstallEngine(ProviderRegistry.Default());
        var r = await engine.RollbackAsync(entry, a.Has("--dry-run"), ct);
        if (r.Success) Out.Ok(r.Message); else Out.Error(r.Message);
        return r.Success ? (r.RebootRequired ? ExitCodes.RebootRequired : ExitCodes.Ok) : ExitCodes.Error;
    }
}
