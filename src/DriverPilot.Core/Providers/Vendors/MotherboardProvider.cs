using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Vendors;

/// <summary>A BIOS release published by a motherboard vendor.</summary>
public sealed record BoardBiosRelease(string Version, DateTime? ReleaseDate, string? DownloadUrl, string? Sha256, string? Description);

/// <summary>
/// Motherboard BIOS checks for self-built PCs. BIOS updates are never flashed automatically: every result is an
/// <see cref="UpdateCategory.Bios"/> + <see cref="InstallKind.ManualLink"/> pointing at the vendor's support page.
/// <list type="bullet">
/// <item>ASUS: www.asus.com/support/api/product.asmx/GetPDBIOS (public JSON, works with a plain client).</item>
/// <item>MSI: www.msi.com/api/v1/product/support/panel is tried, but MSI's CDN currently answers automated clients
/// with 403; in that case a reminder card (BIOS age + official support page) is shown for a BIOS older than a year.</item>
/// <item>Gigabyte / ASRock: their support pages sit behind bot protection (Akamai / Incapsula) and there is no public
/// API, so nothing is reported for them.</item>
/// </list>
/// </summary>
public sealed class MotherboardProvider : IDriverProvider
{
    internal const string AsusBiosApi = "https://www.asus.com/support/api/product.asmx/GetPDBIOS?website=global&model={0}&cpu=";
    internal const string AsusSupportPage = "https://www.asus.com/supportonly/{0}/helpdesk_bios/";
    internal const string MsiBiosApi = "https://www.msi.com/api/v1/product/support/panel?product={0}&type=bios";
    public const string MsiSupportPage = "https://www.msi.com/Motherboard/{0}/support#bios";

    public string Name => "Anakart";

    public bool IsApplicable(SystemInfo system) =>
        system.IsCustomBuild && !string.IsNullOrWhiteSpace(system.BaseBoardProduct) &&
        BoardVendor(system) is OemVendor.Msi or OemVendor.Asus or OemVendor.Gigabyte or OemVendor.AsRock;

    internal static OemVendor BoardVendor(SystemInfo system)
    {
        var v = VendorDetector.Normalize(system.BaseBoardManufacturer);
        return v is OemVendor.Unknown or OemVendor.Other ? system.Vendor : v;
    }

    public async Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct)
    {
        var system = context.System;
        var product = system.BaseBoardProduct!.Trim();
        switch (BoardVendor(system))
        {
            case OemVendor.Asus:
            {
                var latest = await LookupAsusAsync(context.Http, product, ct);
                var u = latest is null ? null : BuildBiosUpdate(system, latest, "ASUS",
                    string.Format(CultureInfo.InvariantCulture, AsusSupportPage, Uri.EscapeDataString(product)));
                return u is null ? [] : [u];
            }
            case OemVendor.Msi:
            {
                var slug = MsiSlug(product);
                var supportPage = string.Format(CultureInfo.InvariantCulture, MsiSupportPage, slug);
                // The official API is always tried first with our own (honest) client; it starts working on its own
                // if MSI ever allows automated access. Until then an old BIOS produces a reminder card instead.
                IReadOnlyList<DriverUpdate> Reminder()
                {
                    var r = BuildBiosReminder(system, "MSI", supportPage, DateTime.Today);
                    return r is null ? [] : [r];
                }
                var json = await VendorHttp.GetStringAsync(context.Http,
                    string.Format(CultureInfo.InvariantCulture, MsiBiosApi, Uri.EscapeDataString(slug)),
                    "msi-bios-" + slug, ct, s => s.TrimStart().StartsWith('{'));
                if (json is null)
                {
                    Log.Warn($"MSI BIOS listesi alınamadı ({slug}); MSI otomatik erişimi engelliyor olabilir. BIOS yaşına göre hatırlatma yapılacak.");
                    return Reminder();
                }
                BoardBiosRelease? latest;
                try { latest = ParseMsiBios(json); }
                catch (JsonException ex)
                {
                    Log.Warn($"MSI BIOS yanıtı okunamadı: {ex.Message}");
                    return Reminder();
                }
                if (latest is null) return Reminder();
                var u = BuildBiosUpdate(system, latest, "MSI", supportPage, compareByDateOnly: true);
                return u is null ? [] : [u];
            }
            default:
                Log.Info($"{system.BaseBoardManufacturer}: herkese açık BIOS sürüm servisi yok; anakart BIOS kontrolü yapılmadı.");
                return [];
        }
    }

    public Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct) =>
        Task.FromResult(context.DryRun ? VendorInstaller.DryRun(update) : VendorInstaller.ManualLink(update));

    private static async Task<BoardBiosRelease?> LookupAsusAsync(HttpClient http, string product, CancellationToken ct)
    {
        // SMBIOS names are usually identical to ASUS model names; some carry "(WI-FI)" which ASUS writes without brackets.
        var candidates = new List<string> { product };
        var noParens = Regex.Replace(product.Replace("(", " ").Replace(")", " "), @"\s+", " ").Trim();
        if (noParens != product) candidates.Add(noParens);

        foreach (var model in candidates)
        {
            var json = await VendorHttp.GetStringAsync(http,
                string.Format(CultureInfo.InvariantCulture, AsusBiosApi, Uri.EscapeDataString(model)),
                "asus-bios-" + model, ct, s => s.Contains("\"Status\"", StringComparison.Ordinal));
            if (json is null) return null; // network problem already logged
            try
            {
                var latest = ParseAsusBios(json);
                if (latest is not null) return latest;
            }
            catch (JsonException ex)
            {
                Log.Warn($"ASUS BIOS yanıtı okunamadı: {ex.Message}");
                return null;
            }
        }
        Log.Info($"ASUS: '{product}' için BIOS listesi bulunamadı.");
        return null;
    }

    // ---------------------------------------------------------------- pure logic (unit tested)

    /// <summary>"B450M MORTAR MAX (MS-7B89)" → "B450M-MORTAR-MAX" (MSI URL slug).</summary>
    public static string MsiSlug(string product)
    {
        var s = Regex.Replace(product, @"\(MS-[0-9A-Z]+\)", "", RegexOptions.IgnoreCase);
        s = s.Replace("(", " ").Replace(")", " ");
        return Regex.Replace(s.Trim(), @"\s+", "-");
    }

    /// <summary>Parses GetPDBIOS and returns the newest released BIOS (null on "FAIL").</summary>
    internal static BoardBiosRelease? ParseAsusBios(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!string.Equals(Str(root, "Status"), "SUCCESS", StringComparison.OrdinalIgnoreCase)) return null;
        if (!root.TryGetProperty("Result", out var result) || result.ValueKind != JsonValueKind.Object) return null;
        if (!result.TryGetProperty("Obj", out var objs) || objs.ValueKind != JsonValueKind.Array) return null;

        var releases = new List<BoardBiosRelease>();
        foreach (var obj in objs.EnumerateArray())
        {
            if (!string.Equals(Str(obj, "Name"), "BIOS", StringComparison.OrdinalIgnoreCase)) continue;
            if (!obj.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array) continue;
            foreach (var f in files.EnumerateArray())
            {
                var version = Str(f, "Version");
                if (string.IsNullOrWhiteSpace(version) || Str(f, "IsRelease") is "0") continue;
                string? url = null;
                if (f.TryGetProperty("DownloadUrl", out var dl) && dl.ValueKind == JsonValueKind.Object)
                    url = Str(dl, "Global");
                DateTime? date = DateTime.TryParseExact(Str(f, "ReleaseDate"), ["yyyy/MM/dd", "yyyy/M/d", "yyyy-MM-dd"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                var desc = Str(f, "Description")?.Trim('"').Replace("<br/>", " ").Replace("<br />", " ");
                var sha = Str(f, "sha256");
                releases.Add(new BoardBiosRelease(version.Trim(), date, url?.Replace(" ", "%20"),
                    string.IsNullOrWhiteSpace(sha) ? null : sha, desc));
            }
        }
        return releases
            .OrderByDescending(r => DriverVersion.Parse(r.Version))
            .ThenByDescending(r => r.ReleaseDate)
            .FirstOrDefault();
    }

    /// <summary>
    /// Best-effort parser for MSI's support API: collects objects carrying a version, a release date and a
    /// download.msi.com URL, and returns the newest by date. (Not verified against a live response — MSI blocks
    /// automated clients — so only dates are used for comparison.)
    /// </summary>
    internal static BoardBiosRelease? ParseMsiBios(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var found = new List<BoardBiosRelease>();
        Walk(doc.RootElement);
        return found.Where(r => r.ReleaseDate is not null).MaxBy(r => r.ReleaseDate);

        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in e.EnumerateArray()) Walk(x);
                return;
            }
            if (e.ValueKind != JsonValueKind.Object) return;
            string? version = null, url = null;
            DateTime? date = null;
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) { Walk(p.Value); continue; }
                if (p.Value.ValueKind != JsonValueKind.String) continue;
                var v = p.Value.GetString() ?? "";
                var n = p.Name.ToLowerInvariant();
                if (n.Contains("version")) version ??= v;
                else if ((n.Contains("date") || n.Contains("release")) &&
                         DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date ??= d;
                else if (v.StartsWith("https://download.msi.com/", StringComparison.OrdinalIgnoreCase)) url ??= v;
            }
            if (version is not null && url is not null)
                found.Add(new BoardBiosRelease(version, date, url, null, null));
        }
    }

    internal static DriverUpdate? BuildBiosUpdate(SystemInfo system, BoardBiosRelease latest, string vendor, string supportPage,
        bool compareByDateOnly = false)
    {
        bool newer;
        var installedVersion = DriverVersion.Parse(system.BiosVersion);
        var candidateVersion = DriverVersion.Parse(latest.Version);
        if (!compareByDateOnly && !installedVersion.IsEmpty && !candidateVersion.IsEmpty &&
            installedVersion.Parts.Count == candidateVersion.Parts.Count)
            newer = candidateVersion > installedVersion;
        else if (latest.ReleaseDate is { } rd && system.BiosReleaseDate is { } id)
            newer = rd.Date > id.Date.AddDays(1);
        else
            return null; // cannot compare reliably → stay quiet

        if (!newer) return null;
        var security = latest.Description is { } d &&
                       Regex.IsMatch(d, @"CVE-|vulnerab|security|güvenlik", RegexOptions.IgnoreCase);
        return new DriverUpdate
        {
            Id = $"{vendor.ToLowerInvariant()}-bios-{latest.Version}",
            Title = $"{vendor} {system.BaseBoardProduct} BIOS {latest.Version}",
            Source = "Anakart",
            Category = UpdateCategory.Bios,
            Severity = security ? UpdateSeverity.Recommended : UpdateSeverity.Optional,
            InstallKind = InstallKind.ManualLink,
            DeviceName = $"{system.BaseBoardManufacturer} {system.BaseBoardProduct}".Trim(),
            Manufacturer = vendor,
            CurrentVersion = system.BiosVersion,
            CurrentDate = system.BiosReleaseDate,
            NewVersion = latest.Version,
            NewDate = latest.ReleaseDate,
            DownloadUrl = latest.DownloadUrl,
            Sha256 = latest.Sha256,
            InfoUrl = supportPage,
            RebootRequired = true,
            Description = "Anakart BIOS güncellemesi otomatik yapılmaz. Üreticinin sayfasındaki yönergelere göre " +
                          "(ör. BIOS içindeki flash aracı) güncelleyin; işlem sırasında elektriğin kesilmemesine dikkat edin." +
                          (string.IsNullOrWhiteSpace(latest.Description) ? "" : $" Değişiklikler: {latest.Description}"),
        };
    }

    /// <summary>BIOS younger than this produces no reminder (avoids nagging about a recently updated board).</summary>
    internal const int ReminderMinAgeDays = 365;

    /// <summary>
    /// Reminder used when the vendor's BIOS list cannot be read automatically: no newer version is claimed, the card
    /// only states the installed BIOS age and links the official support page. Null for a BIOS younger than a year.
    /// </summary>
    internal static DriverUpdate? BuildBiosReminder(SystemInfo system, string vendor, string supportPage, DateTime today)
    {
        if (system.BiosReleaseDate is not { } released) return null;
        var days = (today.Date - released.Date).TotalDays;
        if (days < ReminderMinAgeDays) return null;
        var years = (days / 365.25).ToString("0.#", CultureInfo.InvariantCulture);
        var flashTool = vendor.Equals("MSI", StringComparison.OrdinalIgnoreCase) ? " (MSI'de M-Flash)" : "";
        return new DriverUpdate
        {
            Id = $"{vendor.ToLowerInvariant()}-bios-check",
            Title = $"{vendor} {system.BaseBoardProduct} BIOS güncellemesini kontrol edin",
            Source = "Anakart",
            Category = UpdateCategory.Bios,
            Severity = days >= 2 * 365 ? UpdateSeverity.Recommended : UpdateSeverity.Optional,
            InstallKind = InstallKind.ManualLink,
            DeviceName = $"{system.BaseBoardManufacturer} {system.BaseBoardProduct}".Trim(),
            Manufacturer = vendor,
            CurrentVersion = system.BiosVersion,
            CurrentDate = released,
            InfoUrl = supportPage,
            RebootRequired = true,
            Description = $"Kurulu BIOS {system.BiosVersion} ({released:dd.MM.yyyy}, {years} yıllık). {vendor} BIOS sürüm listesine " +
                          "otomatik erişime izin vermediği için yeni sürüm olup olmadığı doğrulanamadı. Üreticinin destek sayfasından " +
                          $"kontrol edin. Güncelleme BIOS içindeki flash aracıyla{flashTool} yapılır; işlem sırasında elektrik kesilmemelidir.",
        };
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Null ? null : v.ToString()
            : null;
}
