using System.Text.RegularExpressions;
using System.Xml.Linq;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>
/// Lenovo (ThinkPad / ThinkCentre / ThinkStation) updates from the public System Update catalogs:
/// https://download.lenovo.com/catalog/{MachineType}_Win11.xml (fallback _Win10.xml) lists package descriptors whose
/// Dependencies/DetectInstall rules are evaluated locally (see <see cref="LenovoRuleEvaluator"/>).
/// </summary>
public sealed class LenovoProvider : IDriverProvider
{
    public const string CatalogBaseUrl = "https://download.lenovo.com/catalog/";
    private const string CacheVendor = "Lenovo";

    public string Name => "Lenovo";

    /// <summary>Max parallel descriptor downloads.</summary>
    public int MaxParallelDownloads { get; init; } = 6;

    public bool IsApplicable(SystemInfo system) =>
        system.Vendor == OemVendor.Lenovo && !string.IsNullOrWhiteSpace(system.PlatformId);

    public static IReadOnlyList<string> CatalogUrls(string machineType, bool windows11)
    {
        var mt = machineType.Trim().ToUpperInvariant();
        var w11 = $"{CatalogBaseUrl}{mt}_Win11.xml";
        var w10 = $"{CatalogBaseUrl}{mt}_Win10.xml";
        return windows11 ? [w11, w10] : [w10, w11];
    }

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        var system = context.System;
        if (!IsApplicable(system)) return [];
        var packages = await LoadPackagesAsync(system.PlatformId!, system.IsWindows11, context.Http, ct).ConfigureAwait(false);
        var updates = SelectUpdates(packages, system, context.Devices);
        Log.Info($"Lenovo: {packages.Count} paket incelendi, {updates.Count} güncelleme bulundu.");
        return updates;
    }

    /// <summary>Downloads (or reads from cache) the model catalog and all package descriptors it lists.</summary>
    public async Task<IReadOnlyList<LenovoPackage>> LoadPackagesAsync(string machineType, bool windows11, HttpClient http, CancellationToken ct)
    {
        string? catalogPath = null;
        foreach (var url in CatalogUrls(machineType, windows11))
        {
            try
            {
                catalogPath = await OemCatalogCache.GetAsync(url, CacheVendor, http, ct).ConfigureAwait(false);
                Log.Info($"Lenovo kataloğu: {url}");
                break;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                Log.Debug($"Lenovo kataloğu yok: {url}");
            }
        }
        if (catalogPath is null)
        {
            Log.Warn($"Lenovo: {machineType} makine tipi için katalog bulunamadı.");
            return [];
        }

        var entries = LenovoPackage.ParseCatalog(await File.ReadAllTextAsync(catalogPath, ct).ConfigureAwait(false));
        var result = new LenovoPackage?[entries.Count];
        using var gate = new SemaphoreSlim(Math.Max(1, MaxParallelDownloads));
        var tasks = entries.Select(async (entry, i) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var path = await OemCatalogCache.GetAsync(entry.Location, CacheVendor, http, ct, entry.Sha256).ConfigureAwait(false);
                result[i] = LenovoPackage.Parse(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), entry.Location, entry.Category);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"Lenovo paket tanımı okunamadı ({entry.Location}): {ex.Message}");
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return result.OfType<LenovoPackage>().ToList();
    }

    /// <summary>
    /// Picks packages whose Dependencies are definitely met and whose DetectInstall is definitely not met.
    /// When several versions of a package (same name) apply, only the newest is considered (LSUClient behaviour).
    /// </summary>
    public List<DriverUpdate> SelectUpdates(IReadOnlyList<LenovoPackage> packages, SystemInfo system, IReadOnlyList<DeviceInfo> devices)
    {
        var evaluator = new LenovoRuleEvaluator(system, devices);
        var applicable = new List<LenovoPackage>();
        foreach (var p in packages)
        {
            var deps = evaluator.Evaluate(p.Dependencies);
            if (deps == RuleResult.True) applicable.Add(p);
            else Log.Debug($"Lenovo {p.Id}: uygulanamaz ({deps}).");
        }

        var updates = new List<DriverUpdate>();
        foreach (var group in applicable.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var newest = group.OrderByDescending(p => p.ReleaseDate ?? DateTime.MinValue)
                .ThenByDescending(p => DriverVersion.Parse(p.Version)).First();
            var installed = evaluator.Evaluate(newest.DetectInstall);
            if (installed != RuleResult.False)
            {
                Log.Debug($"Lenovo {newest.Id}: kurulu veya belirlenemedi ({installed}).");
                continue;
            }
            if (newest.InstallerUrl is null)
            {
                Log.Debug($"Lenovo {newest.Id}: kurulum dosyası tanımlı değil.");
                continue;
            }
            updates.Add(ToUpdate(newest, system, FindRelatedDevice(newest, evaluator)));
        }
        return updates;
    }

    private static DeviceInfo? FindRelatedDevice(LenovoPackage p, LenovoRuleEvaluator evaluator)
    {
        var driverIds = p.DetectInstall?.Descendants("_Driver").Elements("HardwareID").Select(e => e.Value.Trim()).ToList() ?? [];
        if (driverIds.Count > 0 && evaluator.MatchDevices(driverIds).FirstOrDefault() is { } d) return d;
        var pnpIds = p.Dependencies?.Descendants("_PnPID").Select(e => e.Value.Trim()).Where(s => s.Length > 0).ToList() ?? [];
        return pnpIds.Count > 0 ? evaluator.MatchDevices(pnpIds).FirstOrDefault() : null;
    }

    public static UpdateCategory MapCategory(LenovoPackage p) => p.PackageType switch
    {
        3 => UpdateCategory.Bios,
        4 => UpdateCategory.Firmware,
        1 => UpdateCategory.Application,
        2 => UpdateCategory.Driver,
        _ => p.Title.Contains("BIOS", StringComparison.OrdinalIgnoreCase) ? UpdateCategory.Bios : UpdateCategory.Other,
    };

    public static UpdateSeverity MapSeverity(int severity) => severity switch
    {
        1 => UpdateSeverity.Critical,
        3 => UpdateSeverity.Optional,
        _ => UpdateSeverity.Recommended,
    };

    private DriverUpdate ToUpdate(LenovoPackage p, SystemInfo system, DeviceInfo? device)
    {
        var category = MapCategory(p);
        return new DriverUpdate
        {
            Id = $"lenovo:{p.DescriptorFileName}",
            Title = p.Title,
            Source = Name,
            Category = category,
            Severity = MapSeverity(p.Severity),
            InstallKind = InstallKind.Executable,
            DeviceName = device?.Name,
            DeviceInstanceId = device?.InstanceId,
            HardwareId = device?.HardwareIds.FirstOrDefault(),
            DeviceClass = device?.ClassName ?? p.Category,
            Manufacturer = p.Vendor,
            CurrentVersion = category == UpdateCategory.Bios ? system.BiosVersion : device?.DriverVersion,
            CurrentDate = category == UpdateCategory.Bios ? system.BiosReleaseDate : device?.DriverDate,
            NewVersion = p.Version,
            NewDate = p.ReleaseDate,
            DownloadUrl = p.InstallerUrl,
            SizeBytes = p.InstallerSize,
            Sha256 = p.InstallerSha256,
            SilentArguments = p.InstallType.Equals("INF", StringComparison.OrdinalIgnoreCase) ? p.InfFile : p.InstallCommand,
            RebootRequired = p.RebootType is 1 or 3 or 4 or 5,
            InfoUrl = p.ReadmeUrl,
            Description = p.Category,
            Payload = p,
        };
    }

    public async Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        var package = update.Payload as LenovoPackage ?? await ReloadPackageAsync(update, context.Scan.Http, ct).ConfigureAwait(false);
        if (package is null)
            return OemInstall.Fail("Lenovo paket tanımı bulunamadı; lütfen yeniden tarayın.");

        var isInf = package.InstallType.Equals("INF", StringComparison.OrdinalIgnoreCase);
        var command = isInf ? $"pnputil /add-driver {package.InfFile} /install" : package.InstallCommand;
        if (string.IsNullOrWhiteSpace(command) || (isInf && string.IsNullOrWhiteSpace(package.InfFile)))
            return OemInstall.Fail("Paket sessiz kurulum komutu içermiyor.");

        if (context.DryRun)
            return new ProviderInstallResult(true, false, OemInstall.DryRunMessage(update,
                $"{package.InstallerName} indirilip doğrulanacak" +
                (package.ExtractCommand is null ? "" : $", '{package.ExtractCommand}' ile açılacak") +
                $" ve '{command}' çalıştırılacaktı."));

        Elevation.Require("Lenovo paket kurulumu");
        var (file, error) = await OemInstall.DownloadVerifiedAsync(update, context, ct).ConfigureAwait(false);
        if (error is not null) return error;
        var workDir = Path.GetDirectoryName(file)!;

        if (package.ExtractCommand is not null)
        {
            context.Progress?.Report("Paket açılıyor...");
            var (exe, args) = SplitCommand(package.ExtractCommand, workDir);
            if (exe is null) return OemInstall.Fail($"Açma komutu çalıştırılamadı: {package.ExtractCommand}");
            if (!IsAllowedExecutable(exe, workDir)) return OemInstall.Fail($"Paket dışı program çalıştırılmadı: {exe}");
            var extract = await ProcessRunner.RunAsync(exe, args, OemInstall.ExtractTimeout, ct, workDir).ConfigureAwait(false);
            if (!extract.Success)
                return OemInstall.Fail($"Paket açılamadı (çıkış kodu {extract.ExitCode}).", extract.ExitCode);
        }

        context.Progress?.Report($"Kuruluyor: {update.Title}");
        ProcessResult result;
        if (isInf)
        {
            var inf = ExpandPackagePath(package.InfFile!, workDir, quoteIfNeeded: false);
            if (!Path.IsPathRooted(inf)) inf = Path.Combine(workDir, inf);
            result = await ProcessRunner.RunAsync(ProcessRunner.SystemTool("pnputil.exe"), $"/add-driver \"{inf}\" /install",
                OemInstall.InstallerTimeout, ct, workDir).ConfigureAwait(false);
            // pnputil: 3010 = reboot required, 259 = nothing to install (already newer).
            return OemInstall.MapExitCode(result, [259], package.RebootType is 1 or 3 or 4 or 5);
        }

        var (installExe, installArgs) = SplitCommand(package.InstallCommand!, workDir);
        if (installExe is null) return OemInstall.Fail($"Kurulum komutu bulunamadı: {package.InstallCommand}");
        if (!IsAllowedExecutable(installExe, workDir)) return OemInstall.Fail($"Paket dışı program çalıştırılmadı: {installExe}");
        result = await ProcessRunner.RunAsync(installExe, installArgs, OemInstall.InstallerTimeout, ct, workDir, killOnTimeout: false).ConfigureAwait(false);
        return MapLenovoExitCode(result, package);
    }

    public static ProviderInstallResult MapLenovoExitCode(ProcessResult result, LenovoPackage package)
    {
        var rebootType = package.RebootType is 1 or 3 or 4 or 5;
        if (!result.TimedOut && package.SuccessCodes.Contains(result.ExitCode))
        {
            var reboot = rebootType || result.ExitCode is 3010 or 1641;
            return new ProviderInstallResult(true, reboot, reboot ? "Kuruldu, yeniden başlatma gerekiyor." : "Kuruldu.", result.ExitCode);
        }
        if (result.TimedOut || result.ExitCode is 3010 or 1641) return OemInstall.MapExitCode(result, null, rebootType);
        return OemInstall.Fail($"Kurulum başarısız veya beklenmeyen çıkış kodu ({result.ExitCode}; başarılı kodlar: " +
                               $"{string.Join(", ", package.SuccessCodes)}).", result.ExitCode);
    }

    private async Task<LenovoPackage?> ReloadPackageAsync(DriverUpdate update, HttpClient http, CancellationToken ct)
    {
        // Id = "lenovo:<descriptor file>", descriptor lives next to the installer.
        if (update.DownloadUrl is null || !update.Id.StartsWith("lenovo:", StringComparison.Ordinal)) return null;
        var url = update.DownloadUrl[..(update.DownloadUrl.LastIndexOf('/') + 1)] + update.Id["lenovo:".Length..];
        try
        {
            var path = await OemCatalogCache.GetAsync(url, CacheVendor, http, ct).ConfigureAwait(false);
            return LenovoPackage.Parse(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Lenovo paket tanımı yeniden yüklenemedi ({url}): {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Replaces %PACKAGEPATH% with the extraction folder. In argument text the path is quoted when it contains spaces
    /// (Lenovo writes e.g. <c>/DIR=%PACKAGEPATH%</c> unquoted).
    /// </summary>
    public static string ExpandPackagePath(string text, string packagePath, bool quoteIfNeeded = true)
    {
        var dir = packagePath.TrimEnd('\\');
        var expanded = Regex.Replace(text, "%PACKAGEPATH%(\\\\?)", m =>
        {
            var hasSlash = m.Groups[1].Value.Length > 0;
            if (quoteIfNeeded && dir.Contains(' '))
            {
                // Quote just the directory when it is followed by more path, or the whole value otherwise.
                var start = m.Index;
                var precededByQuote = start > 0 && text[start - 1] == '"';
                if (!precededByQuote && !hasSlash) return $"\"{dir}\"";
            }
            return dir + "\\";
        }, RegexOptions.IgnoreCase);
        expanded = Regex.Replace(expanded, "%WINDOWS%", Environment.GetFolderPath(Environment.SpecialFolder.Windows).Replace("$", "$$"),
            RegexOptions.IgnoreCase);
        return Environment.ExpandEnvironmentVariables(expanded);
    }

    /// <summary>
    /// Catalog commands may only start a program from the downloaded (signature-checked) package folder, or a
    /// small set of Windows installers. Anything else (cmd.exe, powershell.exe, ...) is refused.
    /// </summary>
    internal static bool IsAllowedExecutable(string exe, string packageDir)
    {
        var full = Path.GetFullPath(exe);
        var dir = Path.GetFullPath(packageDir).TrimEnd('\\') + "\\";
        if (full.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return true;
        string[] allowed = ["msiexec.exe", "pnputil.exe"];
        return allowed.Any(a => full.Equals(ProcessRunner.SystemTool(a), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Splits a Lenovo command line into an existing executable and its arguments, trying ever shorter prefixes
    /// (absolute or relative to the package folder) like LSUClient's Split-ExecutableAndArguments.
    /// </summary>
    public static (string? Exe, string Args) SplitCommand(string command, string packagePath)
    {
        var cmd = command.Trim();
        if (cmd.StartsWith("START /WAIT", StringComparison.OrdinalIgnoreCase)) cmd = cmd[11..].TrimStart();

        // Tokens of the unexpanded command never contain the package path's spaces, so split before expanding.
        var tokens = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var dir = packagePath.TrimEnd('\\') + "\\";
        for (var end = tokens.Length; end >= 1; end--)
        {
            var candidate = ExpandPackagePath(string.Join(' ', tokens[..end]), packagePath, quoteIfNeeded: false).Trim('"');
            string? found = null;
            try
            {
                if (Path.IsPathRooted(candidate) && File.Exists(candidate)) found = candidate;
                else if (File.Exists(Path.Combine(dir, candidate))) found = Path.Combine(dir, candidate);
            }
            catch (ArgumentException)
            {
                // Invalid path characters in this prefix; try a shorter one.
            }
            if (found is null) continue;
            return (Path.GetFullPath(found), ExpandPackagePath(string.Join(' ', tokens[end..]), packagePath));
        }
        return (null, "");
    }
}
