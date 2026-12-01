using System.Xml;
using System.Xml.Linq;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>One &lt;package&gt; entry of a Lenovo model catalog (e.g. 20XW_Win11.xml).</summary>
public sealed record LenovoCatalogEntry(string Location, string? Category, string? Sha256);

/// <summary>
/// A Lenovo package descriptor (the per-package XML used by System Update / Thin Installer / LSUClient).
/// Reference: https://github.com/jantari/LSUClient and Lenovo's "System Update Suite" deployment guide.
/// </summary>
public sealed class LenovoPackage
{
    public string Id { get; init; } = "";
    /// <summary>Package family name; several versions of the same package share it.</summary>
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Vendor { get; init; }
    public DateTime? ReleaseDate { get; init; }
    /// <summary>1 = Critical, 2 = Recommended, 3 = Optional.</summary>
    public int Severity { get; init; } = 2;
    /// <summary>0 = reserved, 1 = Application, 2 = Driver, 3 = BIOS, 4 = Firmware.</summary>
    public int PackageType { get; init; }
    /// <summary>0 = none, 1 = forces reboot, 3 = requires reboot, 4 = power off, 5 = delayed reboot.</summary>
    public int RebootType { get; init; }
    public string? Category { get; init; }

    public string? ExtractCommand { get; init; }
    /// <summary>"cmd" (run <see cref="InstallCommand"/>) or "INF" (pnputil <see cref="InfFile"/>).</summary>
    public string InstallType { get; init; } = "cmd";
    public string? InstallCommand { get; init; }
    public string? InfFile { get; init; }
    public IReadOnlyList<int> SuccessCodes { get; init; } = [0];

    public string? InstallerName { get; init; }
    /// <summary>The &lt;CRC&gt; value, which is a SHA-256 hash in current descriptors.</summary>
    public string? InstallerSha256 { get; init; }
    public long? InstallerSize { get; init; }
    public string? ReadmeName { get; init; }

    public XElement? Dependencies { get; init; }
    public XElement? DetectInstall { get; init; }

    /// <summary>URL of the descriptor itself; installer and readme live in the same folder.</summary>
    public string DescriptorUrl { get; init; } = "";

    public string BaseUrl => DescriptorUrl.Length == 0 ? "" : DescriptorUrl[..(DescriptorUrl.LastIndexOf('/') + 1)];
    public string? InstallerUrl => InstallerName is null || BaseUrl.Length == 0 ? null : BaseUrl + InstallerName;
    public string? ReadmeUrl => ReadmeName is null || BaseUrl.Length == 0 ? null : BaseUrl + ReadmeName;
    public string DescriptorFileName => DescriptorUrl.Length == 0 ? "" : DescriptorUrl[(DescriptorUrl.LastIndexOf('/') + 1)..];

    public static IReadOnlyList<LenovoCatalogEntry> ParseCatalog(string xml)
    {
        var doc = XDocument.Parse(xml);
        return doc.Root?.Elements("package")
            .Select(p => new LenovoCatalogEntry(
                (string?)p.Element("location") ?? "",
                (string?)p.Element("category"),
                p.Elements("checksum").FirstOrDefault(c => string.Equals((string?)c.Attribute("type"), "sha256",
                    StringComparison.OrdinalIgnoreCase))?.Value.Trim()))
            .Where(e => e.Location.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];
    }

    public static LenovoPackage Parse(string xml, string descriptorUrl, string? category = null) =>
        Parse(XDocument.Parse(xml, LoadOptions.None), descriptorUrl, category);

    public static LenovoPackage Parse(XDocument doc, string descriptorUrl, string? category = null)
    {
        var p = doc.Root ?? throw new XmlException("Boş paket tanımı");
        if (p.Name.LocalName != "Package") throw new XmlException($"Beklenmeyen kök öğe: {p.Name.LocalName}");

        var install = p.Element("Install");
        var installerFile = p.Element("Files")?.Element("Installer")?.Element("File");
        var readmeFile = p.Element("Files")?.Element("Readme")?.Element("File");
        var crc = ((string?)installerFile?.Element("CRC"))?.Trim();

        return new LenovoPackage
        {
            Id = (string?)p.Attribute("id") ?? "",
            Name = (string?)p.Attribute("name") ?? (string?)p.Attribute("id") ?? "",
            Version = ((string?)p.Attribute("version") ?? "").Trim(),
            Title = FirstDesc(p.Element("Title")) ?? (string?)p.Attribute("name") ?? "",
            Vendor = (string?)p.Element("Vendor"),
            ReleaseDate = OemMatching.ParseDate((string?)p.Element("ReleaseDate")),
            Severity = IntAttr(p.Element("Severity"), "type") ?? 2,
            PackageType = IntAttr(p.Element("PackageType"), "type") ?? 0,
            RebootType = IntAttr(p.Element("Reboot"), "type") ?? 0,
            Category = category,
            ExtractCommand = NullIfEmpty((string?)p.Element("ExtractCommand")),
            InstallType = (string?)install?.Attribute("type") ?? "cmd",
            InstallCommand = NullIfEmpty((string?)install?.Elements("Cmdline").FirstOrDefault()),
            InfFile = NullIfEmpty((string?)install?.Element("INFCmd")?.Element("INFfile")
                                  ?? (string?)install?.Element("INFCmd")?.Attribute("INFfile")),
            SuccessCodes = ParseCodes((string?)install?.Attribute("rc")),
            InstallerName = NullIfEmpty((string?)installerFile?.Element("Name")),
            InstallerSha256 = crc is { Length: 64 } ? crc : null,
            InstallerSize = long.TryParse((string?)installerFile?.Element("Size"), out var size) ? size : null,
            ReadmeName = NullIfEmpty((string?)readmeFile?.Element("Name")),
            Dependencies = p.Element("Dependencies"),
            DetectInstall = p.Element("DetectInstall"),
            DescriptorUrl = descriptorUrl,
        };
    }

    private static string? FirstDesc(XElement? title) =>
        NullIfEmpty(title?.Elements("Desc").FirstOrDefault(d => (string?)d.Attribute("id") == "EN")?.Value
                    ?? title?.Elements("Desc").FirstOrDefault()?.Value);

    private static int? IntAttr(XElement? e, string attr) =>
        int.TryParse((string?)e?.Attribute(attr), out var v) ? v : null;

    private static IReadOnlyList<int> ParseCodes(string? rc)
    {
        var codes = (rc ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => long.TryParse(s, out var v) ? (int?)unchecked((int)v) : null)
            .OfType<int>().ToList();
        return codes.Count == 0 ? [0] : codes;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
