using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>
/// Dell client systems. The per-model catalog listed in CatalogIndexPC.cab (the one Dell Command | Update uses; small,
/// refreshed daily, SHA-256 hashes) is preferred, with the all-in-one CatalogPC.cab (filtered by SystemSKU while
/// streaming) as fallback. Drivers are matched through PCI/USB/generic hardware IDs and the installed INF version is
/// compared with the per-INF version of DCH entries (or the package vendorVersion for legacy entries, only when both are
/// a.b.c.d); BIOS against the SMBIOS version. Firmware and application packages are not offered because their installed version cannot
/// be read reliably without Dell's inventory collector.
/// <para>
/// Install: the Dell Update Package is run as <c>"DUP.exe" /s /l="log"</c> (silent, log; no /r so we never reboot and no /f
/// so Dell's own dependency/downgrade checks stay active). For BIOS/firmware, when Dell Command | Update is installed it
/// is preferred (InstallKind.OemTool) because it suspends BitLocker:
/// <c>dcu-cli.exe /applyUpdates -silent -reboot=disable -autoSuspendBitLocker=enable -updateType=bios|firmware -outputLog="..."</c>.
/// dcu-cli has no per-package selector, so it applies every applicable update of that type (normally the single BIOS).
/// </para>
/// </summary>
public sealed class DellProvider : IDriverProvider
{
    public const string CatalogIndexUrl = "https://downloads.dell.com/catalog/CatalogIndexPC.cab";
    public const string FullCatalogUrl = "https://downloads.dell.com/catalog/CatalogPC.cab";
    private const string CacheVendor = "Dell";

    public static readonly string[] DcuCliCandidates =
    [
        @"C:\Program Files\Dell\CommandUpdate\dcu-cli.exe",
        @"C:\Program Files (x86)\Dell\CommandUpdate\dcu-cli.exe",
    ];

    public string Name => "Dell";

    /// <summary>Path of dcu-cli.exe, or null to always run DUPs directly. Defaults to an installed Dell Command | Update.</summary>
    public string? DcuCliPath { get; init; } = DcuCliCandidates.FirstOrDefault(File.Exists);

    /// <summary>Skip CatalogIndexPC and use the big CatalogPC.cab directly.</summary>
    public bool UseFullCatalogOnly { get; init; }

    public bool IsApplicable(SystemInfo system) =>
        system.Vendor == OemVendor.Dell && !string.IsNullOrWhiteSpace(system.PlatformId);

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        if (!IsApplicable(context.System)) return [];
        var components = await LoadComponentsAsync(context.System.PlatformId!, context.Http, ct).ConfigureAwait(false);
        var updates = SelectUpdates(components, context.System, context.Devices);
        Log.Info($"Dell: {components.Count} paket incelendi, {updates.Count} güncelleme bulundu.");
        return updates;
    }

    /// <summary>Loads the catalog entries that support <paramref name="systemSku"/>.</summary>
    public async Task<IReadOnlyList<DellComponent>> LoadComponentsAsync(string systemSku, HttpClient http, CancellationToken ct)
    {
        var sku = systemSku.Trim().ToUpperInvariant();
        if (!UseFullCatalogOnly)
        {
            try
            {
                var indexXml = await OemCatalogCache.ExpandCabAsync(
                    await OemCatalogCache.GetAsync(CatalogIndexUrl, CacheVendor, http, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                DellModelCatalogRef? model;
                await using (var s = File.OpenRead(indexXml)) model = DellCatalog.FindModelCatalog(s, sku);
                if (model is not null)
                {
                    var cab = await OemCatalogCache.GetAsync(model.Url, CacheVendor, http, ct, model.Sha256).ConfigureAwait(false);
                    var xml = await OemCatalogCache.ExpandCabAsync(cab, ct).ConfigureAwait(false);
                    await using var stream = File.OpenRead(xml);
                    var list = DellCatalog.ParseComponents(stream, sku).ToList();
                    Log.Info($"Dell model kataloğu: {model.Url} ({list.Count} paket)");
                    if (list.Count > 0) return list;
                }
                else Log.Info($"Dell: {sku} için model kataloğu yok, tam katalog kullanılacak.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"Dell model kataloğu alınamadı: {ex.Message}. Tam katalog kullanılacak.");
            }
        }

        var fullXml = await OemCatalogCache.ExpandCabAsync(
            await OemCatalogCache.GetAsync(FullCatalogUrl, CacheVendor, http, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        await using var full = File.OpenRead(fullXml);
        var components = DellCatalog.ParseComponents(full, sku).ToList();
        Log.Info($"Dell tam katalog: {components.Count} paket ({sku})");
        return components;
    }

    /// <summary>Whether the package lists the running Windows (x64; Windows 11 entries required on Windows 11).</summary>
    public static bool SupportsOs(DellComponent c, SystemInfo system)
    {
        if (c.OperatingSystems.Count == 0) return true; // BIOS packages are OS independent
        return c.OperatingSystems.Any(o =>
            (o.Arch is null || o.Arch.Equals("x64", StringComparison.OrdinalIgnoreCase)) &&
            !o.Display.Contains("ARM", StringComparison.OrdinalIgnoreCase) &&
            o.MajorVersion == 10 &&
            (system.IsWindows11
                ? o.Display.Contains("Windows 11", StringComparison.OrdinalIgnoreCase)
                : o.Display.Contains("Windows 10", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The component's device entry that matches <paramref name="device"/> (PCI, USB or generic hardware ID), if any.</summary>
    public static DellDevice? MatchDevice(DellComponent c, DeviceInfo device)
    {
        List<OemMatching.PciId>? pciIds = null;
        List<(string Vid, string Pid)>? usbIds = null;
        foreach (var d in c.Devices)
        {
            if (d.IsExtensionInf) continue;
            if (d.Pci.Count > 0)
            {
                pciIds ??= OemMatching.PciIds(device).ToList();
                foreach (var p in d.Pci)
                foreach (var id in pciIds)
                {
                    if (id.Vendor != p.VendorId || id.Device != p.DeviceId) continue;
                    if (p.SubVendorId is null || p.SubDeviceId is null || id.SubSystem == p.SubDeviceId + p.SubVendorId) return d;
                }
            }
            if (d.Pnp.Count > 0)
            {
                usbIds ??= OemMatching.UsbIds(device).ToList();
                if (d.Pnp.Any(p => usbIds.Contains((p.VendorId, p.ProductId)))) return d;
            }
            if (d.HardwareIds.Count > 0 && d.HardwareIds.Any(h => OemMatching.HasHardwareId(device, h))) return d;
        }
        return null;
    }

    public static bool MatchesDevice(DellComponent c, DeviceInfo device) => MatchDevice(c, device) is not null;

    public List<DriverUpdate> SelectUpdates(IReadOnlyList<DellComponent> components, SystemInfo system, IReadOnlyList<DeviceInfo> devices)
    {
        var updates = new List<DriverUpdate>();
        var usable = components.Where(c => SupportsOs(c, system) && c.Path.Length > 0).ToList();

        // Drivers: per device keep the highest applicable package, offer it when its INF version is newer than the installed one.
        var best = new Dictionary<string, (DellComponent Component, DeviceInfo Device, string Version)>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in usable.Where(c => c.ComponentType.Equals("DRVR", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var device in devices)
            {
                if (MatchDevice(c, device) is not { } match) continue;
                var version = match.Version ?? c.VendorVersion;
                if (!best.TryGetValue(device.InstanceId, out var cur) || IsHigher(version, c, cur.Version, cur.Component))
                    best[device.InstanceId] = (c, device, version);
            }
        }
        foreach (var group in best.Values.GroupBy(b => b.Component.ReleaseId))
        {
            var pick = group.OrderByDescending(g => g.Device.IsMissingDriver).First();
            var device = pick.Device;
            var needs = device.IsMissingDriver ||
                        (OemMatching.IsFourPartVersion(pick.Version) && OemMatching.IsFourPartVersion(device.DriverVersion) &&
                         DriverVersion.Parse(pick.Version) > DriverVersion.Parse(device.DriverVersion));
            if (needs) updates.Add(ToUpdate(pick.Component, device, UpdateCategory.Driver, device.DriverVersion, device.DriverDate, pick.Version));
        }

        // BIOS: the newest package for this SKU vs the running BIOS.
        var bios = usable.Where(c => c.ComponentType.Equals("BIOS", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => DriverVersion.Parse(c.VendorVersion)).ThenByDescending(c => c.ReleaseDate).FirstOrDefault();
        if (bios is not null && IsNewerBios(bios.VendorVersion, system.BiosVersion))
            updates.Add(ToUpdate(bios, null, UpdateCategory.Bios, system.BiosVersion, system.BiosReleaseDate, bios.VendorVersion));

        return updates;
    }

    private static bool IsHigher(string versionA, DellComponent a, string versionB, DellComponent b)
    {
        var c = DriverVersion.Parse(versionA).CompareTo(DriverVersion.Parse(versionB));
        return c != 0 ? c > 0 : (a.ReleaseDate ?? DateTime.MinValue) > (b.ReleaseDate ?? DateTime.MinValue);
    }

    /// <summary>Dell BIOS versions are either "1.25.0" or legacy "A07"; only like-for-like strings are compared.</summary>
    public static bool IsNewerBios(string candidate, string? installed)
    {
        if (string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(candidate)) return false;
        var c = candidate.Trim();
        var i = installed.Trim();
        if (char.IsLetter(c[0]) != char.IsLetter(i[0])) return false;
        if (char.IsLetter(c[0]) && char.ToUpperInvariant(c[0]) != char.ToUpperInvariant(i[0])) return false;
        var cv = DriverVersion.Parse(c);
        var iv = DriverVersion.Parse(i);
        return !cv.IsEmpty && !iv.IsEmpty && cv > iv;
    }

    public static UpdateSeverity MapSeverity(int criticality) => criticality switch
    {
        2 or 4 => UpdateSeverity.Critical,
        3 => UpdateSeverity.Optional,
        _ => UpdateSeverity.Recommended,
    };

    private bool UseDcuFor(UpdateCategory category) =>
        DcuCliPath is not null && category is UpdateCategory.Bios or UpdateCategory.Firmware;

    private DriverUpdate ToUpdate(DellComponent c, DeviceInfo? device, UpdateCategory category, string? currentVersion, DateTime? currentDate,
        string newVersion)
    {
        // CatalogPC names look like "Intel ... Driver,3.11.100.7733,A00"; strip the version suffix.
        var title = c.Name;
        var comma = title.IndexOf(',');
        if (comma > 0 && title[(comma + 1)..].Contains(c.VendorVersion, StringComparison.Ordinal)) title = title[..comma];
        return new DriverUpdate
        {
            Id = $"dell:{c.ReleaseId}",
            Title = $"{title} ({c.ReleaseId})",
            Source = Name,
            Category = category,
            Severity = MapSeverity(c.Criticality),
            InstallKind = UseDcuFor(category) ? InstallKind.OemTool : InstallKind.Executable,
            DeviceName = device?.Name,
            DeviceInstanceId = device?.InstanceId,
            HardwareId = device?.HardwareIds.FirstOrDefault(),
            DeviceClass = device?.ClassName ?? c.Category,
            Manufacturer = "Dell",
            CurrentVersion = currentVersion,
            CurrentDate = currentDate,
            NewVersion = newVersion,
            NewDate = c.ReleaseDate,
            DownloadUrl = c.DownloadUrl,
            SizeBytes = c.Size,
            Sha256 = c.Sha256,
            Md5 = c.Md5,
            SilentArguments = "/s /l=<log>",
            RebootRequired = category is UpdateCategory.Bios or UpdateCategory.Firmware,
            InfoUrl = c.InfoUrl,
            Description = c.Description,
            Payload = c,
        };
    }

    public async Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        var useDcu = update.InstallKind == InstallKind.OemTool && DcuCliPath is not null && File.Exists(DcuCliPath);
        var log = Path.Combine(context.WorkDirectory, $"{update.Id.Replace(':', '_')}.log");
        var dcuArgs = $"/applyUpdates -silent -reboot=disable -autoSuspendBitLocker=enable -updateType={DcuUpdateType(update.Category)} -outputLog=\"{log}\"";

        if (context.DryRun)
            return new ProviderInstallResult(true, false, useDcu
                ? OemInstall.DryRunMessage(update, $"'dcu-cli.exe {dcuArgs}' çalıştırılacaktı.")
                : OemInstall.DryRunMessage(update, $"{Path.GetFileName(update.DownloadUrl)} indirilip doğrulanacak ve '/s /l=\"{log}\"' ile kurulacaktı."));

        Elevation.Require("Dell güncelleme paketi kurulumu");
        Directory.CreateDirectory(context.WorkDirectory);

        if (useDcu)
        {
            context.Progress?.Report("Dell Command | Update çalıştırılıyor...");
            var r = await ProcessRunner.RunAsync(DcuCliPath!, dcuArgs, OemInstall.InstallerTimeout, ct, context.WorkDirectory, killOnTimeout: false).ConfigureAwait(false);
            return MapDcuExitCode(r);
        }

        var (file, error) = await OemInstall.DownloadVerifiedAsync(update, context, ct).ConfigureAwait(false);
        if (error is not null) return error;
        context.Progress?.Report($"Kuruluyor: {update.Title}");
        var result = await ProcessRunner.RunAsync(file!, $"/s /l=\"{log}\"", OemInstall.InstallerTimeout, ct, context.WorkDirectory, killOnTimeout: false)
            .ConfigureAwait(false);
        return MapDupExitCode(result);
    }

    private static string DcuUpdateType(UpdateCategory c) => c switch
    {
        UpdateCategory.Bios => "bios",
        UpdateCategory.Firmware => "firmware",
        UpdateCategory.Application or UpdateCategory.Utility => "application",
        _ => "driver",
    };

    /// <summary>Dell Update Package exit codes (Dell KB 000148745).</summary>
    public static ProviderInstallResult MapDupExitCode(ProcessResult r)
    {
        if (r.TimedOut) return OemInstall.MapExitCode(r);
        return r.ExitCode switch
        {
            0 => new ProviderInstallResult(true, false, "Kuruldu.", 0),
            2 => new ProviderInstallResult(true, true, "Kuruldu, yeniden başlatma gerekiyor.", 2),
            6 => new ProviderInstallResult(true, true, "Kuruldu, sistem yeniden başlatılıyor.", 6),
            1 => OemInstall.Fail("Dell güncelleme paketi başarısız oldu (1).", 1),
            3 => OemInstall.Fail("Paket uygulanmadı: aynı veya daha yeni sürüm zaten kurulu (3).", 3),
            4 => OemInstall.Fail("Paket uygulanmadı: gerekli ön koşul bulunamadı (4).", 4),
            5 => OemInstall.Fail("Paket bu sistem için uygun değil (5).", 5),
            7 => OemInstall.Fail("BIOS parolası gerekli veya hatalı (7).", 7),
            8 => OemInstall.Fail("Daha eski BIOS sürümüne geçiş engellendi (8).", 8),
            _ => OemInstall.MapExitCode(r),
        };
    }

    /// <summary>dcu-cli exit codes (Dell Command | Update CLI reference).</summary>
    public static ProviderInstallResult MapDcuExitCode(ProcessResult r)
    {
        if (r.TimedOut) return OemInstall.MapExitCode(r);
        return r.ExitCode switch
        {
            0 => new ProviderInstallResult(true, false, "Dell Command | Update ile kuruldu.", 0),
            1 => new ProviderInstallResult(true, true, "Dell Command | Update ile kuruldu, yeniden başlatma gerekiyor.", 1),
            5 => OemInstall.Fail("Bekleyen bir yeniden başlatma var; önce sistemi yeniden başlatın (5).", 5),
            500 => OemInstall.Fail("Dell Command | Update uygulanabilir güncelleme bulamadı (500).", 500),
            _ => OemInstall.Fail($"Dell Command | Update başarısız (çıkış kodu {r.ExitCode}).", r.ExitCode),
        };
    }
}
