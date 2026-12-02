using System.Text.RegularExpressions;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>
/// HP business PCs via the HP Image Assistant (HPIA) reference files:
/// https://hpia.hpcloud.hp.com/ref/{platform}/{platform}_64_{11.0.25h2}.cab, where platform is the baseboard product id
/// (lower case in the URL). Devices in the reference are matched by hardware ID and their driver version compared with
/// the installed one; BIOS SoftPaqs are matched by BIOS family.
/// </summary>
public sealed partial class HpProvider : IDriverProvider
{
    public const string ReferenceBaseUrl = "https://hpia.hpcloud.hp.com/ref/";
    private const string CacheVendor = "HP";

    /// <summary>Windows feature releases, newest first, used as fallbacks when the current one has no reference file yet.</summary>
    private static readonly string[] KnownReleases = ["26h2", "26h1", "25h2", "24h2", "23h2", "22h2", "21h2"];

    public string Name => "HP";

    public bool IsApplicable(SystemInfo system) =>
        system.Vendor == OemVendor.HP && !string.IsNullOrWhiteSpace(system.PlatformId);

    /// <summary>OS version suffixes to try, current display version first, then older releases of the same Windows.</summary>
    public static IReadOnlyList<string> OsVersionCandidates(SystemInfo system)
    {
        var prefix = system.IsWindows11 || system.OsBuild == 0 ? "11.0" : "10.0";
        var current = system.OsDisplayVersion?.Trim().ToLowerInvariant();
        if (current is not null && !ReleaseRegex().IsMatch(current)) current = null;
        var list = new List<string>();
        if (current is not null) list.Add($"{prefix}.{current}");
        foreach (var r in KnownReleases)
        {
            if (prefix == "10.0" && string.CompareOrdinal(r, "22h2") > 0) continue; // Windows 10 ended with 22H2
            if (current is null || string.CompareOrdinal(r, current) < 0) list.Add($"{prefix}.{r}");
        }
        return list.Distinct().ToList();
    }

    [GeneratedRegex(@"^\d{2}h[12]$")]
    private static partial Regex ReleaseRegex();

    public static string ReferenceUrl(string platformId, string osVersion)
    {
        var p = platformId.Trim().ToLowerInvariant(); // the server is case-sensitive: /ref/880d/ works, /ref/880D/ is 404
        return $"{ReferenceBaseUrl}{p}/{p}_64_{osVersion}.cab";
    }

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        if (!IsApplicable(context.System)) return [];
        var reference = await LoadReferenceAsync(context.System.PlatformId!, OsVersionCandidates(context.System), context.Http, ct)
            .ConfigureAwait(false);
        if (reference is null) return [];
        var updates = SelectUpdates(reference, context.System, context.Devices);
        Log.Info($"HP: {reference.SoftPaqs.Count} SoftPaq incelendi, {updates.Count} güncelleme bulundu.");
        return updates;
    }

    /// <summary>Downloads (or reuses) and parses the first reference file that exists for the platform.</summary>
    public async Task<HpReference?> LoadReferenceAsync(string platformId, IReadOnlyList<string> osVersions, HttpClient http, CancellationToken ct)
    {
        foreach (var os in osVersions)
        {
            var url = ReferenceUrl(platformId, os);
            string cab;
            try
            {
                cab = await OemCatalogCache.GetAsync(url, CacheVendor, http, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                Log.Debug($"HP referans dosyası yok: {url}");
                continue;
            }
            var xml = await OemCatalogCache.ExpandCabAsync(cab, ct).ConfigureAwait(false);
            Log.Info($"HP referans dosyası: {url}");
            return HpReference.Load(xml);
        }
        Log.Warn($"HP: {platformId} platformu için referans dosyası bulunamadı ({string.Join(", ", osVersions)}).");
        return null;
    }

    public List<DriverUpdate> SelectUpdates(HpReference reference, SystemInfo system, IReadOnlyList<DeviceInfo> devices)
    {
        var byHardwareId = new Dictionary<string, List<DeviceInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in devices)
        foreach (var h in d.HardwareIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!byHardwareId.TryGetValue(h, out var list)) byHardwareId[h] = list = [];
            list.Add(d);
        }

        var found = new Dictionary<string, DriverUpdate>(StringComparer.OrdinalIgnoreCase);
        foreach (var refDevice in reference.Devices)
        {
            if (!byHardwareId.TryGetValue(refDevice.DeviceId, out var machineDevices)) continue;
            foreach (var device in machineDevices)
            {
                var needsUpdate = device.IsMissingDriver ||
                                  OemMatching.IsNewerDriver(refDevice.DriverVersion, refDevice.DriverDate, device.DriverVersion, device.DriverDate);
                if (!needsUpdate) continue;
                foreach (var spId in refDevice.SoftPaqIds)
                {
                    if (found.ContainsKey(spId) || !reference.SoftPaqs.TryGetValue(spId, out var sp)) continue;
                    if (MapCategory(sp.Category) == UpdateCategory.Bios) continue; // BIOS is handled by family below
                    found[spId] = ToUpdate(sp, device, device.DriverVersion, device.DriverDate, refDevice.DriverVersion, refDevice.DriverDate);
                }
            }
        }

        if (ParseBiosVersion(system.BiosVersion) is { } bios)
        {
            foreach (var rule in reference.BiosRules.Where(r => r.Family.Equals(bios.Family, StringComparison.OrdinalIgnoreCase)))
            {
                if (found.ContainsKey(rule.SoftPaqId) || !reference.SoftPaqs.TryGetValue(rule.SoftPaqId, out var sp)) continue;
                var detail = sp.BiosDetails.FirstOrDefault(b => b.Family.Equals(bios.Family, StringComparison.OrdinalIgnoreCase));
                var newVersion = detail?.Version ?? sp.Version;
                if (DriverVersion.Parse(newVersion) > DriverVersion.Parse(bios.Version))
                    found[sp.Id] = ToUpdate(sp, null, system.BiosVersion, system.BiosReleaseDate, newVersion, detail?.Date ?? sp.DateReleased,
                        UpdateCategory.Bios);
            }
        }
        return found.Values.ToList();
    }

    [GeneratedRegex(@"^\s*(?<fam>[A-Z0-9]{2,4})\s+Ver\.?\s*(?<ver>\d+(\.\d+)+)", RegexOptions.IgnoreCase)]
    private static partial Regex BiosRegex();

    /// <summary>HP SMBIOS version strings look like "T76 Ver. 01.26.01" (family + version).</summary>
    public static (string Family, string Version)? ParseBiosVersion(string? biosVersion)
    {
        if (biosVersion is null) return null;
        var m = BiosRegex().Match(biosVersion);
        return m.Success ? (m.Groups["fam"].Value.ToUpperInvariant(), m.Groups["ver"].Value) : null;
    }

    public static UpdateCategory MapCategory(string? category)
    {
        var c = category ?? "";
        if (c.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)) return UpdateCategory.Bios;
        if (c.Contains("Firmware", StringComparison.OrdinalIgnoreCase)) return UpdateCategory.Firmware;
        if (c.StartsWith("Driver", StringComparison.OrdinalIgnoreCase)) return UpdateCategory.Driver;
        if (c.StartsWith("Software", StringComparison.OrdinalIgnoreCase)) return UpdateCategory.Application;
        if (c.StartsWith("Utility", StringComparison.OrdinalIgnoreCase) || c.StartsWith("Diagnostic", StringComparison.OrdinalIgnoreCase))
            return UpdateCategory.Utility;
        return UpdateCategory.Other;
    }

    public static UpdateSeverity MapSeverity(string? releaseType) => releaseType?.Trim().ToLowerInvariant() switch
    {
        "critical" => UpdateSeverity.Critical,
        _ => UpdateSeverity.Recommended, // "Routine" and "Recommended"
    };

    [GeneratedRegex(@"(\.(exe|bat|cmd|msi)\b)|(^""?sp\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SilentCommandRegex();

    /// <summary>Some SoftPaqs say "Not support", "None" or a sentence instead of a command.</summary>
    public static bool HasSilentInstall(string? silentInstall) =>
        !string.IsNullOrWhiteSpace(silentInstall) && SilentCommandRegex().IsMatch(silentInstall.Trim());

    private DriverUpdate ToUpdate(HpSoftPaq sp, DeviceInfo? device, string? currentVersion, DateTime? currentDate,
        string? newVersion, DateTime? newDate, UpdateCategory? category = null)
    {
        var cat = category ?? MapCategory(sp.Category);
        return new DriverUpdate
        {
            Id = $"hp:{sp.Id}",
            Title = $"{sp.Name} ({sp.Id})",
            Source = Name,
            Category = cat,
            Severity = MapSeverity(sp.ReleaseType),
            InstallKind = HasSilentInstall(sp.SilentInstall) ? InstallKind.Executable : InstallKind.ManualLink,
            DeviceName = device?.Name,
            DeviceInstanceId = device?.InstanceId,
            HardwareId = device?.HardwareIds.FirstOrDefault(),
            DeviceClass = device?.ClassName ?? sp.Category,
            Manufacturer = sp.Vendor,
            CurrentVersion = currentVersion,
            CurrentDate = currentDate,
            NewVersion = newVersion ?? sp.Version,
            NewDate = newDate ?? sp.DateReleased,
            DownloadUrl = sp.Url,
            SizeBytes = sp.Size,
            Sha256 = sp.Sha256,
            Md5 = sp.Md5,
            SilentArguments = sp.SilentInstall,
            RebootRequired = cat is UpdateCategory.Bios or UpdateCategory.Firmware,
            InfoUrl = sp.ReleaseNotesUrl,
            Description = sp.Description,
            Payload = sp,
        };
    }

    public async Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        if (update.InstallKind == InstallKind.ManualLink || !HasSilentInstall(update.SilentArguments))
            return OemInstall.Fail($"Bu SoftPaq sessiz kurulumu desteklemiyor; HP sayfasından elle kurun: {update.InfoUrl ?? update.DownloadUrl}");
        var spId = Path.GetFileNameWithoutExtension(update.DownloadUrl ?? "softpaq");
        if (context.DryRun)
            return new ProviderInstallResult(true, false, OemInstall.DryRunMessage(update,
                $"{spId}.exe indirilip doğrulanacak, '-e -f <klasör> -s' ile açılacak ve '{update.SilentArguments}' çalıştırılacaktı."));

        Elevation.Require("HP SoftPaq kurulumu");
        var (file, error) = await OemInstall.DownloadVerifiedAsync(update, context, ct).ConfigureAwait(false);
        if (error is not null) return error;

        context.Progress?.Report("SoftPaq açılıyor...");
        var extractDir = Path.Combine(context.WorkDirectory, spId);
        Directory.CreateDirectory(extractDir);
        var extract = await ProcessRunner.RunAsync(file!, $"-e -f \"{extractDir}\" -s", OemInstall.ExtractTimeout, ct, context.WorkDirectory)
            .ConfigureAwait(false);
        if (!IsExtracted(extract, extractDir))
            return OemInstall.Fail($"SoftPaq açılamadı (çıkış kodu {extract.ExitCode}).", extract.ExitCode);
        if (extract.ExitCode != 0)
            Log.Debug($"{spId}: SoftPaq {extract.ExitCode} döndürdü ancak paket eksiksiz açıldı; kuruluma devam ediliyor.");

        context.Progress?.Report($"Kuruluyor: {update.Title}");
        var command = update.Category == UpdateCategory.Bios ? OemInstall.StripRebootSwitch(update.SilentArguments!) : update.SilentArguments!;
        if (!OemInstall.IsSafeShellCommand(command))
            return OemInstall.Fail($"Katalogdaki kurulum komutu güvenli değil, çalıştırılmadı: {command}");
        var result = await OemInstall.RunShellCommandAsync(command, extractDir, OemInstall.InstallerTimeout, ct)
            .ConfigureAwait(false);
        return OemInstall.MapExitCode(result, null, update.Category is UpdateCategory.Bios or UpdateCategory.Firmware);
    }

    /// <summary>
    /// Newer SoftPaq wrappers extract the full payload with <c>-e -f &lt;dir&gt; -s</c> but still exit with
    /// 1168 (ERROR_NOT_FOUND). That code is accepted when the payload's top-level files (install.cmd, HPUP.exe,
    /// Package.cat, *.cva) are present; any other non-zero code, a timeout or an empty folder is a failure.
    /// </summary>
    internal const int ExtractCompletedWithNotFound = 1168;

    internal static bool IsExtracted(ProcessResult extract, string extractDir)
    {
        if (extract.TimedOut || !Directory.Exists(extractDir)) return false;
        return extract.ExitCode switch
        {
            0 => Directory.EnumerateFileSystemEntries(extractDir).Any(),
            ExtractCompletedWithNotFound => Directory.EnumerateFiles(extractDir).Any(),
            _ => false,
        };
    }
}
