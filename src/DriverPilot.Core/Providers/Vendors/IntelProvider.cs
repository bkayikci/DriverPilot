using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using DriverPilot.Core.Install;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Vendors;

// ---------------------------------------------------------------- Intel DSA catalog model
// The Intel Driver & Support Assistant downloads its catalog from https://dsadata.intel.com/data/{lang}.
// It is a ZIP with JSON files (plus rule DLLs we never extract or load). software-configurations.json lists
// every package DSA can offer, with hardware-id detection values, versions, Intel download URLs and SHA-1 hashes.

public sealed class IntelDsaPackage
{
    public long Id { get; init; }
    public string? Version { get; init; }
    public DateTime? DisplayReleaseDate { get; init; }
    public string Name { get; init; } = "";
    public string? Url { get; init; }
    public bool IntelSystemOnly { get; init; }
    public string? InstallOptions { get; init; }
    public bool AllowSilentInstallation { get; init; }
    public bool IsBeta { get; init; }
    public List<string> BoardNumbers { get; init; } = [];
    public List<string> ModelNumbers { get; init; } = [];
    public List<IntelDsaFile> Files { get; init; } = [];
    public List<IntelDsaComponent> Components { get; init; } = [];
}

public sealed class IntelDsaFile
{
    public string Url { get; init; } = "";
    public string? Hash { get; init; }
    public long? Size { get; init; }
    public List<string> OperatingSystems { get; init; } = [];
}

public sealed class IntelDsaComponent
{
    public string Category { get; init; } = "";
    public string? Version { get; init; }
    public string? VersionComparisonMask { get; init; }
    public string DetectionType { get; init; } = "";
    public List<string> DetectionValues { get; init; } = [];
    public List<string> OperatingSystemOverrides { get; init; } = [];
}

public sealed class IntelDsaOs
{
    public string DsaId { get; init; } = "";
    public bool CanMatch { get; init; }
    public int? BuildMin { get; init; }
    public int? BuildMax { get; init; }
    public bool Is64Bit { get; init; }
    public bool IsServer { get; init; }
}

public sealed class IntelDsaCatalog
{
    public List<IntelDsaPackage> Packages { get; init; } = [];
    public List<IntelDsaOs> OperatingSystems { get; init; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static IntelDsaCatalog Parse(string softwareConfigurationsJson, string? osJson)
    {
        var packages = JsonSerializer.Deserialize<List<IntelDsaPackage>>(softwareConfigurationsJson, JsonOptions) ?? [];
        var os = new List<IntelDsaOs>();
        if (!string.IsNullOrWhiteSpace(osJson))
        {
            using var doc = JsonDocument.Parse(osJson);
            if (doc.RootElement.TryGetProperty("OperatingSystems", out var arr))
                os = arr.Deserialize<List<IntelDsaOs>>(JsonOptions) ?? [];
        }
        return new IntelDsaCatalog { Packages = packages, OperatingSystems = os };
    }

    /// <summary>Reads the catalog from the DSA data ZIP. Only the two JSON entries are read, in memory.</summary>
    public static IntelDsaCatalog FromZip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        string? Read(string name)
        {
            var e = archive.GetEntry(name);
            if (e is null) return null;
            using var r = new StreamReader(e.Open());
            return r.ReadToEnd();
        }
        var configs = Read("software-configurations.json")
                      ?? throw new InvalidDataException("software-configurations.json bulunamadı");
        return Parse(configs, Read("os.json"));
    }

    /// <summary>DSA operating-system ids matching this machine, e.g. "windows-11-25h2-64".</summary>
    public IReadOnlyList<string> MatchingOsIds(int build, bool is64Bit) =>
        OperatingSystems
            .Where(o => o.CanMatch && !o.IsServer && o.Is64Bit == is64Bit &&
                        o.BuildMin is { } min && build >= min && (o.BuildMax is null || build <= o.BuildMax))
            .Select(o => o.DsaId)
            .ToList();
}

/// <summary>A catalog package selected for a device, with the component that matched.</summary>
public sealed record IntelMatch(IntelDsaPackage Package, IntelDsaComponent Component, IntelDsaFile File, DeviceInfo Device);

/// <summary>
/// Intel graphics / Wi-Fi / Bluetooth / LAN drivers, checked against the public Intel DSA catalog.
/// Intel marks its driver packages as not silently installable (AllowSilentInstallation=false), so those are
/// offered as <see cref="InstallKind.ManualLink"/> with exact versions; silent-capable packages become executables.
/// </summary>
public sealed class IntelProvider : IDriverProvider
{
    internal const string CatalogUrl = "https://dsadata.intel.com/data/en";

    private static readonly string[] SupportedCategories = ["Graphics", "Wireless", "Bluetooth", "LAN"];

    public string Name => "Intel";

    /// <summary>Intel devices exist on most PCs (also AMD boards with Intel Wi-Fi/LAN); the device filter runs in FindUpdatesAsync.</summary>
    public bool IsApplicable(SystemInfo system) => !system.IsVirtualMachine;

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        var intelDevices = context.Devices.Where(IsIntelDevice).ToList();
        if (intelDevices.Count == 0)
        {
            Log.Debug("Intel: Intel grafik/ağ/Bluetooth aygıtı yok; katalog indirilmedi.");
            return [];
        }

        var zip = await VendorHttp.GetBytesAsync(context.Http, CatalogUrl, "intel-dsa-data-en", ct,
            b => b.Length > 4 && b[0] == (byte)'P' && b[1] == (byte)'K');
        if (zip is null)
        {
            Log.Warn("Intel DSA kataloğu alınamadı; Intel sürücü kontrolü atlandı.");
            return [];
        }

        IntelDsaCatalog catalog;
        try
        {
            catalog = IntelDsaCatalog.FromZip(zip);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
        {
            Log.Warn($"Intel DSA kataloğu okunamadı: {ex.Message}");
            return [];
        }

        ct.ThrowIfCancellationRequested();
        return Evaluate(catalog, context.System, intelDevices);
    }

    public async Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        if (context.DryRun) return VendorInstaller.DryRun(update);
        if (update.InstallKind == InstallKind.ManualLink) return VendorInstaller.ManualLink(update);
        var sha1 = (update.Payload as IntelMatch)?.File.Hash;
        return await VendorInstaller.RunExecutableAsync(update, context, MapExitCode, TimeSpan.FromMinutes(30), ct, sha1);
    }

    internal static ProviderInstallResult MapExitCode(ProcessResult r) => r.ExitCode switch
    {
        0 => new(true, false, "Intel sürücüsü kuruldu.", 0),
        3010 or 1641 => new(true, true, "Intel sürücüsü kuruldu, yeniden başlatma gerekiyor.", r.ExitCode),
        _ => new(false, false, $"Intel kurulumu başarısız (çıkış kodu {r.ExitCode}).", r.ExitCode),
    };

    // ---------------------------------------------------------------- pure logic (unit tested)

    internal static bool IsIntelDevice(DeviceInfo d) =>
        d.HardwareIds.Any(h => h.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
                               h.Contains("VID_8087", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<DriverUpdate> Evaluate(IntelDsaCatalog catalog, SystemInfo system, IReadOnlyList<DeviceInfo> devices)
    {
        var is64 = !system.OsArchitecture.Contains("32", StringComparison.Ordinal);
        var osIds = catalog.MatchingOsIds(system.OsBuild, is64);
        var fallbackPrefix = system.IsWindows11 ? "windows-11-" : "windows-10-";
        var archSuffix = is64 ? "-64" : "-32";
        bool OsMatches(IReadOnlyCollection<string> ids) =>
            osIds.Count > 0
                ? ids.Any(i => osIds.Contains(i, StringComparer.OrdinalIgnoreCase))
                : ids.Any(i => i.StartsWith(fallbackPrefix, StringComparison.OrdinalIgnoreCase) &&
                               i.EndsWith(archSuffix, StringComparison.OrdinalIgnoreCase));

        var intelBranded = system.Manufacturer.Contains("Intel", StringComparison.OrdinalIgnoreCase);

        // Best candidate per device (highest component version among the packages that match it).
        var best = new Dictionary<string, IntelMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in catalog.Packages)
        {
            if (pkg.IsBeta || (pkg.IntelSystemOnly && !intelBranded)) continue;
            // Board/model-specific packages need checks DSA does with its rule DLLs; skip them.
            if (pkg.BoardNumbers.Count > 0 || pkg.ModelNumbers.Count > 0) continue;
            var file = pkg.Files.FirstOrDefault(f => OsMatches(f.OperatingSystems) &&
                                                     Uri.TryCreate(f.Url, UriKind.Absolute, out var u) && Downloader.IsTrusted(u));
            if (file is null) continue;

            foreach (var comp in pkg.Components)
            {
                if (!SupportedCategories.Contains(comp.Category, StringComparer.OrdinalIgnoreCase)) continue;
                if (!string.Equals(comp.DetectionType, "Default", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(comp.Version)) continue;
                if (comp.OperatingSystemOverrides.Count > 0 && !OsMatches(comp.OperatingSystemOverrides)) continue;
                var patterns = comp.DetectionValues
                    .Where(v => v.StartsWith("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
                                v.StartsWith("VID_8087", StringComparison.OrdinalIgnoreCase))
                    .Select(DetectionRegex).ToList();
                if (patterns.Count == 0) continue;

                foreach (var dev in devices)
                {
                    if (!dev.HardwareIds.Any(h => patterns.Any(p => p.IsMatch(StripBus(h))))) continue;
                    var candidate = DriverVersion.Parse(comp.Version);
                    if (best.TryGetValue(dev.InstanceId, out var existing) &&
                        DriverVersion.Parse(existing.Component.Version) >= candidate)
                        continue;
                    best[dev.InstanceId] = new IntelMatch(pkg, comp, file, dev);
                }
            }
        }

        var updates = new List<DriverUpdate>();
        foreach (var group in best.Values
                     .Where(m => NeedsUpdate(m.Device, m.Component))
                     .GroupBy(m => m.Package.Id))
        {
            var first = group.First();
            updates.Add(BuildUpdate(first, group.Select(m => m.Device).ToList(), system));
        }
        return updates;
    }

    internal static bool NeedsUpdate(DeviceInfo device, IntelDsaComponent comp)
    {
        if (string.IsNullOrWhiteSpace(device.DriverVersion)) return device.IsMissingDriver;
        return CompareMasked(DriverVersion.Parse(comp.Version), DriverVersion.Parse(device.DriverVersion), comp.VersionComparisonMask) > 0;
    }

    /// <summary>
    /// Compares versions using DSA's mask, where 'O' marks the groups that are compared and 'X' groups are ignored
    /// (e.g. Intel graphics "X.X.O.O": 31.0.101.2115 is compared as 101.2115). No mask = all groups.
    /// </summary>
    internal static int CompareMasked(DriverVersion a, DriverVersion b, string? mask)
    {
        if (string.IsNullOrWhiteSpace(mask)) return a.CompareTo(b);
        var m = mask.Split('.');
        for (var i = 0; i < m.Length; i++)
        {
            if (!m[i].Equals("O", StringComparison.OrdinalIgnoreCase)) continue;
            var x = i < a.Parts.Count ? a.Parts[i] : 0;
            var y = i < b.Parts.Count ? b.Parts[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    /// <summary>"VEN_8086&amp;DEV_02F0&amp;SUBSYS_*8086" → anchored regex matched against a hardware id without its bus prefix.</summary>
    internal static Regex DetectionRegex(string value) =>
        new("^" + Regex.Escape(value.Trim()).Replace("\\*", "[0-9A-Z]*") + "(&|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string StripBus(string hardwareId)
    {
        var i = hardwareId.IndexOf('\\');
        return i >= 0 ? hardwareId[(i + 1)..] : hardwareId;
    }

    private static DriverUpdate BuildUpdate(IntelMatch m, IReadOnlyList<DeviceInfo> devices, SystemInfo system)
    {
        var pkg = m.Package;
        var dev = m.Device;
        var silent = pkg.AllowSilentInstallation;
        var names = string.Join(", ", devices.Select(d => d.Name).Distinct());
        var title = CleanName(pkg.Name);
        return new DriverUpdate
        {
            Id = $"intel-{pkg.Id}",
            Title = $"{title} {m.Component.Version}",
            Source = "Intel",
            Category = UpdateCategory.Driver,
            // Generic Intel drivers can replace OEM-customised ones on brand PCs, so they are only optional there.
            Severity = system.IsCustomBuild ? UpdateSeverity.Recommended : UpdateSeverity.Optional,
            InstallKind = silent ? InstallKind.Executable : InstallKind.ManualLink,
            DeviceName = dev.Name,
            DeviceInstanceId = dev.InstanceId,
            HardwareId = dev.HardwareIds.FirstOrDefault(),
            DeviceClass = dev.ClassName,
            Manufacturer = "Intel",
            CurrentVersion = dev.DriverVersion,
            CurrentDate = dev.DriverDate,
            NewVersion = m.Component.Version,
            NewDate = pkg.DisplayReleaseDate,
            DownloadUrl = m.File.Url,
            SizeBytes = m.File.Size,
            SilentArguments = silent ? pkg.InstallOptions : null,
            InfoUrl = pkg.Url,
            Description = silent
                ? $"Intel kataloğundaki daha yeni sürüm ({names})."
                : $"Intel kataloğunda daha yeni sürüm var ({names}). Intel bu paketi sessiz kurulum için işaretlemediğinden " +
                  "Intel indirme sayfasından veya Intel Driver & Support Assistant ile kurulması önerilir." +
                  (string.IsNullOrWhiteSpace(m.File.Hash) ? "" : $" SHA-1: {m.File.Hash}"),
            Payload = m,
        };
    }

    private static string CleanName(string name) =>
        Regex.Replace(name.Replace("®", "").Replace("™", "").Replace("*", ""), @"\s+", " ").Trim();
}
