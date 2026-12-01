using DriverPilot.Core.Models;
using DriverPilot.Core.Tuning;
using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Health;

public enum HealthStatus { Ok, Info, Warning, Critical }

public sealed record HealthCheck(string Id, string Title, HealthStatus Status, string Message, string? Recommendation = null);

public sealed record DiskHealth(string Name, string MediaType, string BusType, string Health, long SizeBytes);

public static class HealthService
{
    public static Task<List<HealthCheck>> CollectAsync(SystemInfo? system = null, IReadOnlyList<DeviceInfo>? devices = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var checks = new List<HealthCheck>();
            void Try(Func<IEnumerable<HealthCheck>> f, string name)
            {
                try { checks.AddRange(f()); }
                catch (Exception ex) { Log.Debug($"Sağlık kontrolü {name} başarısız: {ex.Message}"); }
            }

            Try(DriveSpace, "drives");
            Try(PhysicalDisks, "disks");
            Try(Memory, "memory");
            Try(Uptime, "uptime");
            Try(PendingReboot, "reboot");
            Try(Defender, "defender");
            Try(Battery, "battery");
            Try(StartupLoad, "startup");
            Try(TempSize, "temp");
            if (system is not null) Try(() => Bios(system), "bios");
            Try(() => FirmwareSettings(system), "bios-settings");
            if (devices is not null) Try(() => ProblemDevices(devices), "devices");
            return checks.OrderByDescending(c => c.Status).ToList();
        }, ct);

    private static IEnumerable<HealthCheck> DriveSpace()
    {
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var pct = d.TotalSize == 0 ? 100 : d.AvailableFreeSpace * 100.0 / d.TotalSize;
            var status = pct < 5 ? HealthStatus.Critical : pct < 15 ? HealthStatus.Warning : HealthStatus.Ok;
            yield return new HealthCheck($"drive-{d.Name[0]}", $"{d.Name.TrimEnd('\\')} boş alan", status,
                $"{Format.Bytes(d.AvailableFreeSpace)} boş / {Format.Bytes(d.TotalSize)} (%{pct:0})",
                status == HealthStatus.Ok ? null : "Temizlik sekmesinden gereksiz dosyaları silin.");
        }
    }

    public static List<DiskHealth> ListDisks() =>
        Wmi.Query("SELECT FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage")
            .Select(d => new DiskHealth(
                d.Str("FriendlyName") ?? "Disk",
                d.Int("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Bilinmiyor" },
                d.Int("BusType") switch { 11 => "SATA", 17 => "NVMe", 7 => "USB", 8 => "RAID", 10 => "SAS", _ => "Diğer" },
                d.Int("HealthStatus") switch { 0 => "Sağlıklı", 1 => "Uyarı", 2 => "Sağlıksız", _ => "Bilinmiyor" },
                (long)d.ULong("Size")))
            .ToList();

    private static IEnumerable<HealthCheck> PhysicalDisks()
    {
        foreach (var d in ListDisks())
        {
            var status = d.Health switch { "Sağlıklı" => HealthStatus.Ok, "Uyarı" => HealthStatus.Warning, "Sağlıksız" => HealthStatus.Critical, _ => HealthStatus.Info };
            yield return new HealthCheck($"disk-{d.Name}", $"Disk: {d.Name}", status,
                $"{d.MediaType} / {d.BusType}, {Format.Bytes(d.SizeBytes)} — {d.Health}",
                status >= HealthStatus.Warning ? "Verilerinizi yedekleyin; disk arızalanıyor olabilir." : null);
        }
    }

    private static IEnumerable<HealthCheck> Memory()
    {
        var os = Wmi.First("SELECT FreePhysicalMemory, TotalVisibleMemorySize FROM Win32_OperatingSystem");
        if (os is null) yield break;
        var total = os.ULong("TotalVisibleMemorySize") * 1024;
        var free = os.ULong("FreePhysicalMemory") * 1024;
        if (total == 0) yield break;
        var usedPct = 100.0 * (total - free) / total;
        var status = usedPct > 90 ? HealthStatus.Warning : HealthStatus.Ok;
        yield return new HealthCheck("memory", "Bellek kullanımı", status,
            $"%{usedPct:0} kullanımda ({Format.Bytes(total - free)} / {Format.Bytes(total)})",
            status == HealthStatus.Ok ? null : "Arka plandaki gereksiz uygulamaları kapatın veya başlangıç programlarını azaltın.");
    }

    private static IEnumerable<HealthCheck> Uptime()
    {
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var status = up.TotalDays > 14 ? HealthStatus.Warning : up.TotalDays > 7 ? HealthStatus.Info : HealthStatus.Ok;
        yield return new HealthCheck("uptime", "Çalışma süresi", status,
            $"{(int)up.TotalDays} gün {up.Hours} saattir yeniden başlatılmadı",
            status == HealthStatus.Ok ? null : "Güncellemelerin tamamlanması ve belleğin boşalması için yeniden başlatın.");
    }

    public static bool IsRebootPending()
    {
        var lm = Registry.LocalMachine; // shared static root key: never dispose
        if (lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") is { } a) { a.Dispose(); return true; }
        if (lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") is { } b) { b.Dispose(); return true; }
        using var sm = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
        return sm?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 };
    }

    private static IEnumerable<HealthCheck> PendingReboot()
    {
        var pending = IsRebootPending();
        yield return new HealthCheck("reboot", "Bekleyen yeniden başlatma", pending ? HealthStatus.Warning : HealthStatus.Ok,
            pending ? "Windows bir yeniden başlatma bekliyor." : "Bekleyen yeniden başlatma yok.",
            pending ? "Sürücü kurmadan önce bilgisayarı yeniden başlatın." : null);
    }

    private static IEnumerable<HealthCheck> Defender()
    {
        var s = Wmi.First("SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus", @"root\Microsoft\Windows\Defender");
        if (s is null)
        {
            yield return new HealthCheck("defender", "Microsoft Defender", HealthStatus.Info, "Defender durumu okunamadı (başka bir antivirüs kullanılıyor olabilir).");
            yield break;
        }
        var av = s.Bool("AntivirusEnabled") == true;
        var rt = s.Bool("RealTimeProtectionEnabled") == true;
        var age = s.Int("AntivirusSignatureAge");
        var status = !av ? HealthStatus.Info : !rt ? HealthStatus.Critical : age > 3 ? HealthStatus.Warning : HealthStatus.Ok;
        var msg = !av ? "Defender devre dışı (başka bir antivirüs etkin olabilir)."
            : !rt ? "Gerçek zamanlı koruma KAPALI." : $"Koruma açık, tanımlar {age} gün önce güncellendi.";
        yield return new HealthCheck("defender", "Microsoft Defender", status, msg,
            status >= HealthStatus.Warning ? "Windows Güvenliği'nden korumayı açın ve tanımları güncelleyin." : null);
    }

    private static IEnumerable<HealthCheck> Battery()
    {
        var b = Wmi.First("SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
        if (b is null) yield break;
        var full = Wmi.First("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\wmi")?.ULong("FullChargedCapacity") ?? 0;
        var design = Wmi.First("SELECT DesignedCapacity FROM BatteryStaticData", @"root\wmi")?.ULong("DesignedCapacity") ?? 0;
        if (full > 0 && design > 0)
        {
            var health = 100.0 * full / design;
            var status = health < 50 ? HealthStatus.Critical : health < 70 ? HealthStatus.Warning : HealthStatus.Ok;
            yield return new HealthCheck("battery", "Pil sağlığı", status, $"Kapasite tasarımın %{health:0}'ı ({full} / {design} mWh)",
                status == HealthStatus.Ok ? null : "Pil yıpranmış; değişim düşünülebilir.");
        }
        else
        {
            yield return new HealthCheck("battery", "Pil", HealthStatus.Info, $"Şarj %{b.Int("EstimatedChargeRemaining")}");
        }
    }

    private static IEnumerable<HealthCheck> StartupLoad()
    {
        var enabled = StartupManager.List().Count(i => i.Enabled);
        var status = enabled > 15 ? HealthStatus.Warning : enabled > 8 ? HealthStatus.Info : HealthStatus.Ok;
        yield return new HealthCheck("startup", "Başlangıç programları", status, $"{enabled} program Windows ile birlikte açılıyor.",
            status == HealthStatus.Ok ? null : "Performans sekmesinden gereksiz başlangıç programlarını kapatın.");
    }

    private static IEnumerable<HealthCheck> TempSize()
    {
        long bytes = 0;
        foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            try { bytes += new FileInfo(f).Length; } catch { }
        }
        var status = bytes > 5L << 30 ? HealthStatus.Warning : bytes > 1L << 30 ? HealthStatus.Info : HealthStatus.Ok;
        yield return new HealthCheck("temp", "Geçici dosyalar", status, $"TEMP klasörü {Format.Bytes(bytes)}",
            status == HealthStatus.Ok ? null : "Tek tuşla temizlik ile silebilirsiniz.");
    }

    private static IEnumerable<HealthCheck> Bios(SystemInfo s)
    {
        if (s.BiosReleaseDate is not { } d) yield break;
        var years = (DateTime.Now - d).TotalDays / 365.25;
        var status = years > 3 ? HealthStatus.Warning : years > 1.5 ? HealthStatus.Info : HealthStatus.Ok;
        yield return new HealthCheck("bios", "BIOS sürümü", status, $"{s.BiosVersion} ({d:dd.MM.yyyy}, {years:0.#} yıl önce)",
            status == HealthStatus.Ok ? null : "Üreticinin destek sayfasında daha yeni BIOS olup olmadığını kontrol edin (güvenlik ve kararlılık düzeltmeleri).");
    }

    /// <summary>
    /// Secure Boot state, and — after a BIOS update — which settings recorded before the update were reset to defaults.
    /// </summary>
    private static IEnumerable<HealthCheck> FirmwareSettings(SystemInfo? system)
    {
        var now = DriverPilot.Core.Bios.BiosSettings.Capture(system, null);
        var before = DriverPilot.Core.Bios.BiosSettings.BeforeUpdate(DriverPilot.Core.Bios.BiosSettings.Load(), system?.BiosVersion);
        if (before is not null)
        {
            var changes = DriverPilot.Core.Bios.BiosSettings.Compare(before, now);
            if (changes.Count > 0)
            {
                yield return new HealthCheck("bios-reset", "BIOS güncellemesinden sonra sıfırlanan ayarlar",
                    changes.Any(c => c.Important) ? HealthStatus.Warning : HealthStatus.Info,
                    $"BIOS {before.BiosVersion} → {system?.BiosVersion}: " + string.Join(", ", changes.Select(c => $"{c.Setting} {c.Before} → {c.After}")),
                    string.Join(" ", changes.Select(c => c.Hint)));
            }
            else
            {
                yield return new HealthCheck("bios-reset", "BIOS güncellemesinden sonraki ayarlar", HealthStatus.Ok,
                    $"Güncellemeden önce kaydedilen ayarlar yerinde ({DriverPilot.Core.Bios.BiosSettings.Describe(now)}).");
            }
        }
        if (now.SecureBoot == false)
            yield return new HealthCheck("secure-boot", "Güvenli Önyükleme (Secure Boot)", HealthStatus.Info, "Kapalı.",
                "BIOS'ta açın (MSI: Settings → Advanced → Windows OS Configuration → Secure Boot). Valorant (Vanguard) gibi hile korumalı oyunlar ve Windows 11 güvenlik özellikleri gerektirir.");
    }

    private static IEnumerable<HealthCheck> ProblemDevices(IReadOnlyList<DeviceInfo> devices)
    {
        var problems = devices.Where(d => d.HasProblem && d.ProblemCode != 22 && d.ProblemCode != 45).ToList();
        if (problems.Count == 0)
        {
            yield return new HealthCheck("devices", "Aygıtlar", HealthStatus.Ok, "Sorunlu aygıt yok.");
            yield break;
        }
        foreach (var d in problems)
        {
            yield return new HealthCheck($"device-{d.InstanceId}", $"Aygıt: {d.Name}",
                d.IsMissingDriver ? HealthStatus.Critical : HealthStatus.Warning, d.ProblemDescription,
                d.IsMissingDriver ? "Sürücüler sekmesinden tarama yapın." : "Aygıtı yeniden başlatın veya sürücüyü güncelleyin.");
        }
    }
}
