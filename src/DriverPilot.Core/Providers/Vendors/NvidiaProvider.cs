using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DriverPilot.Core.Install;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Vendors;

public enum NvidiaDriverBranch
{
    /// <summary>GeForce Game Ready Driver (GRD).</summary>
    GameReady,
    /// <summary>NVIDIA Studio Driver (formerly Creator Ready Driver, "CRD").</summary>
    Studio,
}

/// <summary>A product entry from NVIDIA's lookupValueSearch (TypeID=3): product id + its series id.</summary>
public sealed record NvidiaProduct(string Name, int ProductId, int SeriesId);

/// <summary>A driver release returned by the AjaxDriverService DriverManualLookup endpoint.</summary>
public sealed record NvidiaDriverRelease(
    string Id,
    string Name,
    string Version,
    DateTime? ReleaseDate,
    string DownloadUrl,
    string? DetailsUrl,
    long? SizeBytes,
    bool IsBeta,
    bool IsStudio,
    bool IsDch);

/// <summary>
/// GeForce / RTX driver provider. Uses the same public endpoints as the nvidia.com manual driver search:
/// <list type="bullet">
/// <item>www.nvidia.com/Download/API/lookupValueSearch.aspx (TypeID=2 series, TypeID=3 products) to map the GPU name
/// to psid/pfid,</item>
/// <item>gfwsl.geforce.com AjaxDriverService.php?func=DriverManualLookup for the newest WHQL release.</item>
/// </list>
/// </summary>
public sealed class NvidiaProvider : IDriverProvider
{
    internal const string LookupUrl = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=";
    internal const string DriverServiceUrl =
        "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php";

    /// <summary>NVIDIA operating system ids (lookupValueSearch TypeID=4).</summary>
    internal const int OsWindows11 = 135, OsWindows10x64 = 57;

    /// <summary>
    /// Silent install that keeps the current settings/profiles: -s (silent), -noreboot, -noeula, -nofinish.
    /// "-clean" is deliberately not used because it resets NVIDIA Control Panel settings.
    /// </summary>
    public const string SilentArguments = "-s -noreboot -noeula -nofinish";

    public NvidiaDriverBranch Branch { get; init; } = NvidiaDriverBranch.GameReady;

    public string Name => "NVIDIA";

    public bool IsApplicable(SystemInfo system) => system.Gpus.Any(IsSupportedGpu);

    internal static bool IsSupportedGpu(GpuInfo g) =>
        g.Vendor == GpuVendor.Nvidia &&
        (g.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
         g.Name.Contains("TITAN", StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        var gpus = context.System.Gpus.Where(IsSupportedGpu)
            .GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        if (gpus.Count == 0) return [];

        if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)
        {
            Log.Info("NVIDIA: yalnızca x64 Windows 10/11 destekleniyor; atlandı.");
            return [];
        }

        var productsXml = await VendorHttp.GetStringAsync(context.Http, LookupUrl + "3", "nvidia-lookup-3", ct,
            s => s.Contains("<LookupValueSearch", StringComparison.Ordinal));
        var seriesXml = await VendorHttp.GetStringAsync(context.Http, LookupUrl + "2", "nvidia-lookup-2", ct,
            s => s.Contains("<LookupValueSearch", StringComparison.Ordinal));
        if (productsXml is null)
        {
            Log.Warn("NVIDIA ürün listesi alınamadı; NVIDIA sürücü kontrolü atlandı.");
            return [];
        }

        List<NvidiaProduct> products;
        Dictionary<int, string> series;
        try
        {
            products = ParseProducts(productsXml);
            series = seriesXml is null ? [] : ParseSeries(seriesXml);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
        {
            Log.Warn($"NVIDIA ürün listesi okunamadı: {ex.Message}");
            return [];
        }

        var osId = context.System.IsWindows11 ? OsWindows11 : OsWindows10x64;
        var updates = new List<DriverUpdate>();
        foreach (var gpu in gpus)
        {
            ct.ThrowIfCancellationRequested();
            var product = ResolveProduct(gpu.Name, products, series, context.System.IsLaptop);
            if (product is null)
            {
                Log.Warn($"NVIDIA: '{gpu.Name}' NVIDIA ürün listesinde bulunamadı; atlandı.");
                continue;
            }

            var url = BuildLookupUrl(product, osId, Branch);
            var json = await VendorHttp.GetStringAsync(context.Http, url,
                $"nvidia-dml-{product.SeriesId}-{product.ProductId}-{osId}-{Branch}", ct,
                s => s.TrimStart().StartsWith('{'));
            if (json is null) continue;

            NvidiaDriverRelease? latest;
            try
            {
                latest = SelectLatest(ParseLookup(json), Branch);
            }
            catch (JsonException ex)
            {
                Log.Warn($"NVIDIA sürücü yanıtı okunamadı: {ex.Message}");
                continue;
            }
            if (latest is null)
            {
                Log.Warn($"NVIDIA: {gpu.Name} için {BranchName(Branch)} bulunamadı.");
                continue;
            }

            var update = BuildUpdate(gpu, latest, context, Branch);
            if (update is not null) updates.Add(update);
            else Log.Info($"NVIDIA: {gpu.Name} güncel ({ToNvidiaVersion(gpu.DriverVersion)}; en yeni {latest.Version}).");
        }
        return updates;
    }

    public async Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        if (context.DryRun) return VendorInstaller.DryRun(update);
        if (update.InstallKind == InstallKind.ManualLink) return VendorInstaller.ManualLink(update);
        return await VendorInstaller.RunExecutableAsync(update, context, MapExitCode, TimeSpan.FromMinutes(30), ct);
    }

    /// <summary>
    /// NVIDIA's installer returns 0 on success; 1 (and the MSI-style 3010/1641) when a reboot is needed.
    /// Anything else is treated as a failure.
    /// </summary>
    internal static ProviderInstallResult MapExitCode(ProcessResult r) => r.ExitCode switch
    {
        0 => new(true, false, "NVIDIA sürücüsü kuruldu.", 0),
        1 or 3010 or 1641 => new(true, true, "NVIDIA sürücüsü kuruldu, yeniden başlatma gerekiyor.", r.ExitCode),
        _ => new(false, false, $"NVIDIA kurulumu başarısız (çıkış kodu {r.ExitCode}).", r.ExitCode),
    };

    // ---------------------------------------------------------------- pure helpers (unit tested)

    /// <summary>
    /// Converts a Windows driver version to NVIDIA's public version: the last 5 digits of the last two groups.
    /// 32.0.16.1664 → 616.64, 31.0.15.5222 → 552.22.
    /// </summary>
    public static string? ToNvidiaVersion(string? windowsVersion)
    {
        if (string.IsNullOrWhiteSpace(windowsVersion)) return null;
        var parts = windowsVersion.Trim().Split('.');
        if (parts.Length < 4 || !parts.All(p => p.Length > 0 && p.All(char.IsDigit))) return null;
        var digits = parts[^2] + parts[^1].PadLeft(4, '0');
        if (digits.Length < 5) return null;
        var last5 = digits[^5..];
        return $"{last5[..3]}.{last5[3..]}";
    }

    internal static List<NvidiaProduct> ParseProducts(string xml)
    {
        var doc = XDocument.Parse(xml);
        var list = new List<NvidiaProduct>();
        foreach (var lv in doc.Descendants("LookupValue"))
        {
            var name = lv.Element("Name")?.Value?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            if (!int.TryParse(lv.Element("Value")?.Value, out var id)) continue;
            if (!int.TryParse(lv.Attribute("ParentID")?.Value, out var parent)) continue;
            list.Add(new NvidiaProduct(name, id, parent));
        }
        return list;
    }

    internal static Dictionary<int, string> ParseSeries(string xml)
    {
        var doc = XDocument.Parse(xml);
        var map = new Dictionary<int, string>();
        foreach (var lv in doc.Descendants("LookupValue"))
        {
            if (int.TryParse(lv.Element("Value")?.Value, out var id))
                map[id] = lv.Element("Name")?.Value?.Trim() ?? "";
        }
        return map;
    }

    internal static string NormalizeGpuName(string name)
    {
        var n = name.Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Replace("®", "").Replace("™", "");
        n = Regex.Replace(n, @"\s+", " ").Trim();
        if (n.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase)) n = n[7..];
        return n.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Finds the NVIDIA product for a Windows GPU name. The same name can exist in a desktop and a notebook series
    /// (e.g. "GeForce RTX 2060"), so the series is chosen by the chassis type.
    /// </summary>
    internal static NvidiaProduct? ResolveProduct(string gpuName, IReadOnlyList<NvidiaProduct> products,
        IReadOnlyDictionary<int, string> series, bool isLaptop)
    {
        var key = NormalizeGpuName(gpuName);
        var matches = products.Where(p => NormalizeGpuName(p.Name) == key).ToList();
        if (matches.Count <= 1) return matches.FirstOrDefault();

        bool IsNotebookSeries(NvidiaProduct p) =>
            series.TryGetValue(p.SeriesId, out var s) && s.Contains("Notebook", StringComparison.OrdinalIgnoreCase);
        return matches.FirstOrDefault(p => IsNotebookSeries(p) == isLaptop) ?? matches[0];
    }

    internal static string BuildLookupUrl(NvidiaProduct product, int osId, NvidiaDriverBranch branch) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{DriverServiceUrl}?func=DriverManualLookup&psid={product.SeriesId}&pfid={product.ProductId}&osID={osId}&languageCode=1033&beta=0&isWHQL=0&dltype=-1&dch=1&upCRD={(branch == NvidiaDriverBranch.Studio ? 1 : 0)}&qnf=0&sort1=0&numberOfResults=5");

    /// <summary>Parses a DriverManualLookup response. Returns an empty list for "not found" answers.</summary>
    internal static List<NvidiaDriverRelease> ParseLookup(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<NvidiaDriverRelease>();
        if (Str(root, "Success") == "0" || !root.TryGetProperty("IDS", out var ids) || ids.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in ids.EnumerateArray())
        {
            if (!item.TryGetProperty("downloadInfo", out var info)) continue;
            if (Str(info, "Success") != "1") continue;
            var version = Str(info, "Version");
            var url = Str(info, "DownloadURL");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) continue;
            list.Add(new NvidiaDriverRelease(
                Id: Str(info, "ID") ?? version,
                Name: Uri.UnescapeDataString(Str(info, "Name") ?? "NVIDIA Driver"),
                Version: version.Trim(),
                ReleaseDate: ParseReleaseDate(Str(info, "ReleaseDateTime")),
                DownloadUrl: url.Trim(),
                DetailsUrl: Str(info, "DetailsURL"),
                SizeBytes: VendorText.ParseSize(Str(info, "DownloadURLFileSize")),
                IsBeta: Str(info, "IsBeta") == "1",
                IsStudio: Str(info, "IsCRD") == "1",
                IsDch: Str(info, "IsDC") == "1"));
        }
        return list;
    }

    internal static NvidiaDriverRelease? SelectLatest(IEnumerable<NvidiaDriverRelease> releases, NvidiaDriverBranch branch) =>
        releases
            .Where(r => !r.IsBeta && r.IsStudio == (branch == NvidiaDriverBranch.Studio))
            .Where(r => Downloader.IsTrusted(new Uri(r.DownloadUrl)))
            .OrderByDescending(r => DriverVersion.Parse(r.Version))
            .FirstOrDefault();

    internal static DriverUpdate? BuildUpdate(GpuInfo gpu, NvidiaDriverRelease latest, ScanContext? context, NvidiaDriverBranch branch)
    {
        var current = ToNvidiaVersion(gpu.DriverVersion);
        if (current is not null && DriverVersion.Parse(latest.Version) <= DriverVersion.Parse(current))
            return null;

        var device = gpu.PnpDeviceId is null ? null
            : context?.Devices.FirstOrDefault(d => string.Equals(d.InstanceId, gpu.PnpDeviceId, StringComparison.OrdinalIgnoreCase));
        return new DriverUpdate
        {
            Id = $"nvidia-{latest.Id}",
            Title = $"{latest.Name} {latest.Version}",
            Source = "NVIDIA",
            Category = UpdateCategory.Driver,
            Severity = UpdateSeverity.Recommended,
            InstallKind = InstallKind.Executable,
            DeviceName = gpu.Name,
            DeviceInstanceId = gpu.PnpDeviceId,
            HardwareId = device?.HardwareIds.FirstOrDefault(),
            DeviceClass = "Display",
            Manufacturer = "NVIDIA",
            CurrentVersion = current ?? gpu.DriverVersion,
            CurrentDate = gpu.DriverDate,
            NewVersion = latest.Version,
            NewDate = latest.ReleaseDate,
            DownloadUrl = latest.DownloadUrl,
            SizeBytes = latest.SizeBytes,
            SilentArguments = SilentArguments,
            RebootRequired = false,
            InfoUrl = latest.DetailsUrl,
            Description = $"{gpu.Name} için NVIDIA {BranchName(branch)} {latest.Version}" +
                          (latest.ReleaseDate is { } d ? $" ({d:yyyy-MM-dd})" : "") +
                          ". Mevcut ayarlar korunarak sessiz kurulur.",
        };
    }

    internal static DateTime? ParseReleaseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string[] formats = ["ddd MMM d, yyyy", "ddd MMM dd, yyyy", "yyyy-MM-dd", "MMMM d, yyyy"];
        return DateTime.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)
            ? d
            : null;
    }

    private static string BranchName(NvidiaDriverBranch b) =>
        b == NvidiaDriverBranch.Studio ? "Studio sürücüsü" : "Game Ready sürücüsü";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()
            : null;
}
