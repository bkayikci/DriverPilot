using System.Globalization;
using System.Text.RegularExpressions;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Vendors;

/// <summary>Latest AMD Chipset Software as listed on amd.com's per-chipset driver page.</summary>
public sealed record AmdChipsetRelease(string Version, DateTime? ReleaseDate, string? DownloadUrl);

/// <summary>
/// AMD Radeon graphics and AMD Ryzen chipset drivers.
/// <para>
/// AMD publishes no machine-readable version feed and its downloads require going through amd.com, so this provider
/// never installs anything. It emits at most one <see cref="InstallKind.ManualLink"/> per component family, and only
/// when the installed AMD driver is clearly old (older than <see cref="StaleAfter"/>):
/// </para>
/// <list type="bullet">
/// <item>Chipset: the newest installed AMD chipset component driver date is compared with the latest
/// "AMD Chipset Drivers" release scraped from amd.com/en/support/downloads/drivers.html/chipsets/{socket}/{chipset}.html.</item>
/// <item>Radeon: the GPU driver date only (the Adrenalin package version is not comparable to the INF version);
/// the link points to AMD's Auto-Detect page.</item>
/// </list>
/// </summary>
public sealed class AmdProvider : IDriverProvider
{
    internal const string DriversPage = "https://www.amd.com/en/support/download/drivers.html";
    internal const string ChipsetPageFormat = "https://www.amd.com/en/support/downloads/drivers.html/chipsets/{0}/{1}.html";

    /// <summary>Installed driver age after which a suggestion is made.</summary>
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromDays(365);

    /// <summary>Clock used for age checks (overridable in tests).</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;

    private static readonly Dictionary<string, string> ChipsetSockets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A320"] = "am4", ["B350"] = "am4", ["X370"] = "am4", ["B450"] = "am4", ["X470"] = "am4",
        ["A520"] = "am4", ["B550"] = "am4", ["X570"] = "am4",
        ["A620"] = "am5", ["B650"] = "am5", ["X670"] = "am5", ["B840"] = "am5", ["B850"] = "am5", ["X870"] = "am5",
    };

    public string Name => "AMD";

    public bool IsApplicable(SystemInfo system) =>
        system.Gpus.Any(g => g.Vendor == GpuVendor.Amd) ||
        system.CpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        var updates = new List<DriverUpdate>();
        var now = Now();

        // ---- Chipset (self-built PCs only: on brand PCs the OEM ships validated chipset drivers).
        var chipsetDevices = context.Devices.Where(IsAmdChipsetDevice).ToList();
        if (context.System.IsCustomBuild && chipsetDevices.Count > 0 &&
            context.System.CpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase))
        {
            var newest = chipsetDevices.Where(d => d.DriverDate is not null).MaxBy(d => d.DriverDate);
            if (newest?.DriverDate is { } installedDate && now - installedDate > StaleAfter)
            {
                var page = ChipsetPageUrl(context.System.BaseBoardProduct);
                AmdChipsetRelease? release = null;
                if (page is not null)
                {
                    var html = await VendorHttp.GetStringAsync(context.Http, page, "amd-" + page.Split('/')[^2] + "-" + page.Split('/')[^1], ct,
                        s => s.Contains("Chipset", StringComparison.OrdinalIgnoreCase));
                    release = html is null ? null : ParseChipsetPage(html);
                    if (html is not null && release is null)
                        Log.Warn("AMD yonga seti sayfası okunamadı (sayfa yapısı değişmiş olabilir).");
                }
                var u = BuildChipsetUpdate(newest, chipsetDevices, release, page);
                if (u is not null) updates.Add(u);
            }
            else if (newest is not null)
            {
                Log.Info($"AMD yonga seti sürücüleri yeterince güncel (en yenisi {newest.DriverDate:yyyy-MM-dd}).");
            }
        }

        // ---- Radeon graphics
        foreach (var gpu in context.System.Gpus.Where(g => g.Vendor == GpuVendor.Amd)
                     .GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
        {
            ct.ThrowIfCancellationRequested();
            var u = BuildRadeonUpdate(gpu, context.System, now, StaleAfter);
            if (u is not null)
            {
                updates.Add(u);
                break; // one suggestion for the whole Radeon family
            }
        }
        return updates;
    }

    public Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct) =>
        Task.FromResult(context.DryRun ? VendorInstaller.DryRun(update) : VendorInstaller.ManualLink(update));

    // ---------------------------------------------------------------- pure logic (unit tested)

    /// <summary>AMD chipset/platform devices (PCI vendor 1022 or ACPI AMDI*) that use AMD's own driver packages.</summary>
    internal static bool IsAmdChipsetDevice(DeviceInfo d)
    {
        if (string.Equals(d.ClassName, "Display", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.ClassName, "Media", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.ClassName, "Processor", StringComparison.OrdinalIgnoreCase))
            return false;
        var amdId = d.HardwareIds.Any(h =>
            h.StartsWith(@"PCI\VEN_1022", StringComparison.OrdinalIgnoreCase) ||
            h.StartsWith(@"ACPI\AMDI", StringComparison.OrdinalIgnoreCase));
        var amdProvider = d.DriverProvider is { } p &&
                          (p.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) ||
                           p.StartsWith("AMD", StringComparison.OrdinalIgnoreCase));
        return amdId && amdProvider;
    }

    /// <summary>"B450M MORTAR MAX (MS-7B89)" → https://www.amd.com/.../chipsets/am4/b450.html</summary>
    internal static string? ChipsetPageUrl(string? baseBoardProduct)
    {
        if (string.IsNullOrWhiteSpace(baseBoardProduct)) return null;
        foreach (Match m in Regex.Matches(baseBoardProduct.ToUpperInvariant(), @"(?<![A-Z0-9])([ABX]\d{3})E?(?:M|I)?(?![0-9])"))
        {
            var chipset = m.Groups[1].Value;
            if (ChipsetSockets.TryGetValue(chipset, out var socket))
                return string.Format(CultureInfo.InvariantCulture, ChipsetPageFormat, socket, chipset.ToLowerInvariant());
        }
        return null;
    }

    /// <summary>Extracts the first (Windows 11) "AMD Chipset Drivers" revision + release date from the chipset page.</summary>
    internal static AmdChipsetRelease? ParseChipsetPage(string html)
    {
        var text = VendorText.HtmlToText(html);
        var m = Regex.Match(text,
            @"AMD Chipset Drivers \| Revision Number \| (?<v>\d+(?:\.\d+){2,3}) \|.{0,200}?Release Date \| (?<d>\d{4}-\d{2}-\d{2})",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var link = Regex.Match(html, @"https://drivers\.amd\.com/drivers/amd_chipset_software_[\d.]+\.exe", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            DateTime? date = DateTime.TryParseExact(m.Groups["d"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d) ? d : null;
            return new AmdChipsetRelease(m.Groups["v"].Value, date, link.Success ? link.Value : null);
        }
        if (link.Success)
        {
            var v = Regex.Match(link.Value, @"_(\d+(?:\.\d+){2,3})\.exe$");
            return new AmdChipsetRelease(v.Groups[1].Value, null, link.Value);
        }
        return null;
    }

    internal static DriverUpdate? BuildChipsetUpdate(DeviceInfo newest, IReadOnlyList<DeviceInfo> devices,
        AmdChipsetRelease? release, string? pageUrl)
    {
        // If AMD's latest package is not meaningfully newer than what is installed, stay quiet.
        if (release?.ReleaseDate is { } rd && newest.DriverDate is { } id && rd <= id.AddDays(30))
            return null;

        var componentList = string.Join(", ", devices
            .Where(d => d.DriverVersion is not null)
            .GroupBy(d => d.Name).Select(g => g.OrderByDescending(x => x.DriverDate).First())
            .Select(d => $"{d.Name} {d.DriverVersion} ({d.DriverDate:yyyy-MM-dd})"));
        return new DriverUpdate
        {
            Id = "amd-chipset",
            Title = release is null ? "AMD Chipset Drivers" : $"AMD Chipset Drivers {release.Version}",
            Source = "AMD",
            Category = UpdateCategory.Driver,
            Severity = UpdateSeverity.Optional,
            InstallKind = InstallKind.ManualLink,
            DeviceName = "AMD yonga seti",
            DeviceInstanceId = newest.InstanceId,
            HardwareId = newest.HardwareIds.FirstOrDefault(),
            DeviceClass = newest.ClassName,
            Manufacturer = "AMD",
            CurrentVersion = newest.DriverVersion,
            CurrentDate = newest.DriverDate,
            NewVersion = release?.Version,
            NewDate = release?.ReleaseDate,
            DownloadUrl = release?.DownloadUrl,
            InfoUrl = pageUrl ?? DriversPage,
            Description = "Kurulu AMD yonga seti sürücüleri bir yıldan eski" +
                          (release is null ? "" : $"; AMD'nin en yeni paketi {release.Version}" +
                              (release.ReleaseDate is { } d ? $" ({d:yyyy-MM-dd})" : "")) +
                          ". AMD paket sürümü ile bileşen sürücü sürümleri farklı numaralandığından tarih karşılaştırılmıştır. " +
                          $"Kurulu bileşenler: {componentList}.",
        };
    }

    internal static DriverUpdate? BuildRadeonUpdate(GpuInfo gpu, SystemInfo system, DateTime now, TimeSpan staleAfter)
    {
        if (gpu.DriverDate is not { } date || now - date <= staleAfter) return null;
        return new DriverUpdate
        {
            Id = "amd-radeon",
            Title = "AMD Software: Adrenalin Edition",
            Source = "AMD",
            Category = UpdateCategory.Driver,
            Severity = system.IsCustomBuild ? UpdateSeverity.Recommended : UpdateSeverity.Optional,
            InstallKind = InstallKind.ManualLink,
            DeviceName = gpu.Name,
            DeviceInstanceId = gpu.PnpDeviceId,
            DeviceClass = "Display",
            Manufacturer = "AMD",
            CurrentVersion = gpu.DriverVersion,
            CurrentDate = gpu.DriverDate,
            InfoUrl = DriversPage,
            Description = $"{gpu.Name} sürücüsü {date:yyyy-MM-dd} tarihli (bir yıldan eski). " +
                          "AMD sürüm bilgisi yayımlamadığından en yeni Adrenalin sürümü AMD Auto-Detect sayfasından alınmalıdır.",
        };
    }
}
