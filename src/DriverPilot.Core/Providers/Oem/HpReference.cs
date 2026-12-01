using System.Xml;
using System.Xml.Linq;

namespace DriverPilot.Core.Providers.Oem;

public sealed record HpBiosDetail(string Family, string Version, DateTime? Date);

/// <summary>A SoftPaq from the &lt;Solutions&gt; section of an HP Image Assistant reference file.</summary>
public sealed class HpSoftPaq
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Category { get; init; }
    public string? Version { get; init; }
    public string? Vendor { get; init; }
    /// <summary>Routine / Recommended / Critical.</summary>
    public string? ReleaseType { get; init; }
    public string? SilentInstall { get; init; }
    public string? Url { get; init; }
    public string? ReleaseNotesUrl { get; init; }
    public string? Md5 { get; init; }
    public string? Sha256 { get; init; }
    public long? Size { get; init; }
    public DateTime? DateReleased { get; init; }
    public string? SupportedOs { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<HpBiosDetail> BiosDetails { get; init; } = [];
}

/// <summary>
/// A device from the &lt;Devices&gt; section: the hardware ID HPIA matches and the driver version/date the SoftPaq provides.
/// </summary>
public sealed record HpRefDevice(
    string DeviceId, string? FriendlyName, string? ClassName, string? DriverVersion, DateTime? DriverDate, IReadOnlyList<string> SoftPaqIds);

/// <summary>A BIOS SoftPaq rule from SystemInfo/System/Solutions (BIOS family match).</summary>
public sealed record HpBiosRule(string SoftPaqId, string Family);

/// <summary>
/// Parsed HP Image Assistant reference file (https://hpia.hpcloud.hp.com/ref/{platform}/{platform}_64_{os}.cab).
/// Root &lt;ImagePal&gt; contains SystemInfo (platform, BIOS rules, software), Devices (hardware IDs → SoftPaqs) and
/// Solutions (the SoftPaqs themselves). Solutions-Superseded is ignored.
/// </summary>
public sealed class HpReference
{
    public string? SystemId { get; init; }
    public string? ProductName { get; init; }
    public string? OsVersion { get; init; }
    public string? DisplayVersion { get; init; }
    public IReadOnlyDictionary<string, HpSoftPaq> SoftPaqs { get; init; } = new Dictionary<string, HpSoftPaq>();
    public IReadOnlyList<HpRefDevice> Devices { get; init; } = [];
    public IReadOnlyList<HpBiosRule> BiosRules { get; init; } = [];

    public static HpReference Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Parse(stream);
    }

    public static HpReference Parse(Stream stream)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(stream, settings);
        return Parse(XDocument.Load(reader));
    }

    public static HpReference Parse(XDocument doc)
    {
        var root = doc.Root ?? throw new XmlException("Boş HP referans dosyası");
        if (root.Name.LocalName != "ImagePal") throw new XmlException($"Beklenmeyen kök öğe: {root.Name.LocalName}");
        var system = root.Element("SystemInfo")?.Element("System");

        var softPaqs = new Dictionary<string, HpSoftPaq>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in root.Element("Solutions")?.Elements("UpdateInfo") ?? [])
        {
            var sp = ParseSoftPaq(u);
            if (sp.Id.Length > 0) softPaqs[sp.Id] = sp;
        }

        var devices = (root.Element("Devices")?.Elements("Device") ?? [])
            .Select(d => new HpRefDevice(
                Text(d, "DeviceId") ?? "",
                Text(d, "FriendlyName"),
                Text(d, "ClassName"),
                Text(d, "DriverVersion"),
                OemMatching.ParseDate(Text(d, "DriverDate")),
                d.Element("Solutions")?.Elements("UpdateInfo").Select(x => (string?)x.Attribute("IdRef"))
                    .OfType<string>().ToList() ?? []))
            .Where(d => d.DeviceId.Length > 0 && d.SoftPaqIds.Count > 0)
            .ToList();

        var biosRules = (system?.Element("Solutions")?.Elements("UpdateInfo") ?? [])
            .SelectMany(u => (u.Element("IsApplicable")?.Elements("BIOS") ?? [])
                .Select(b => new HpBiosRule((string?)u.Attribute("IdRef") ?? "", (string?)b.Attribute("Family") ?? "")))
            .Where(r => r.SoftPaqId.Length > 0 && r.Family.Length > 0)
            .ToList();

        return new HpReference
        {
            SystemId = Text(system, "SystemID"),
            ProductName = Text(system, "ProductName"),
            OsVersion = Text(system, "OSVersion"),
            DisplayVersion = Text(system, "DisplayVersion"),
            SoftPaqs = softPaqs,
            Devices = devices,
            BiosRules = biosRules,
        };
    }

    private static HpSoftPaq ParseSoftPaq(XElement u) => new()
    {
        Id = Text(u, "Id") ?? "",
        Name = Text(u, "Name") ?? "",
        Category = Text(u, "Category"),
        Version = Text(u, "Version"),
        Vendor = Text(u, "Vendor"),
        ReleaseType = Text(u, "ReleaseType"),
        SilentInstall = Text(u, "SilentInstall"),
        Url = NormalizeUrl(Text(u, "Url")),
        ReleaseNotesUrl = NormalizeUrl(Text(u, "ReleaseNotesUrl")),
        Md5 = Text(u, "MD5"),
        Sha256 = Text(u, "SHA256"),
        Size = long.TryParse(Text(u, "Size"), out var size) ? size : null,
        DateReleased = OemMatching.ParseDate(Text(u, "DateReleased")),
        SupportedOs = Text(u, "SupportedOS"),
        Description = Text(u, "Description"),
        BiosDetails = (u.Element("DetailFileInformation")?.Elements("BiosDetail") ?? [])
            .Select(b => new HpBiosDetail(Text(b, "BiosFamily") ?? "", Text(b, "BiosVersion") ?? "",
                OemMatching.ParseDate(Text(b, "BiosDate"))))
            .Where(b => b.Family.Length > 0)
            .ToList(),
    };

    /// <summary>Reference files list URLs without a scheme ("ftp.hp.com/pub/softpaq/..."); HP serves them over HTTPS.</summary>
    public static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return u;
        if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return "https://" + u[7..];
        if (u.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)) return "https://" + u[6..];
        return "https://" + u.TrimStart('/');
    }

    private static string? Text(XElement? e, string name)
    {
        var v = e?.Element(name)?.Value.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }
}
