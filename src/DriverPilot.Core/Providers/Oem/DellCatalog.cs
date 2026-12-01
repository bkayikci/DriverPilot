using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace DriverPilot.Core.Providers.Oem;

public sealed record DellPciInfo(string VendorId, string DeviceId, string? SubVendorId, string? SubDeviceId);

/// <summary>USB-style PnP id (PNPID = vendor, PnPProductID = product).</summary>
public sealed record DellPnpInfo(string VendorId, string ProductId);

/// <summary>
/// A device entry of a component. Schema 3.0 DCH packages list one entry per INF (<c>SupportedDCHDevices</c>) with that
/// INF's own version; legacy entries (<c>SupportedDevices</c>) have no version and use the package's vendorVersion.
/// </summary>
public sealed record DellDevice(
    string? Version, string? InfType, IReadOnlyList<DellPciInfo> Pci, IReadOnlyList<DellPnpInfo> Pnp, IReadOnlyList<string> HardwareIds)
{
    public bool IsExtensionInf => string.Equals(InfType, "extension", StringComparison.OrdinalIgnoreCase);
}

public sealed record DellOperatingSystem(string Code, string? Arch, int MajorVersion, string Display);

/// <summary>A &lt;SoftwareComponent&gt; (Dell Update Package) from CatalogPC.xml or a per-model catalog.</summary>
public sealed class DellComponent
{
    public string ReleaseId { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>DRVR, BIOS, FRMW, APAC (application).</summary>
    public string ComponentType { get; init; } = "";
    public string? Category { get; init; }
    public string VendorVersion { get; init; } = "";
    public string? DellVersion { get; init; }
    public DateTime? ReleaseDate { get; init; }
    public string Path { get; init; } = "";
    public string BaseLocation { get; init; } = "downloads.dell.com";
    public string? Md5 { get; init; }
    public string? Sha256 { get; init; }
    public long? Size { get; init; }
    /// <summary>1 = Recommended, 2 = Urgent, 3 = Optional, 4 = Urgent (security fix).</summary>
    public int Criticality { get; init; } = 1;
    public string? InfoUrl { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string> SystemIds { get; init; } = [];
    public IReadOnlyList<DellDevice> Devices { get; init; } = [];
    /// <summary>All PCI IDs over <see cref="Devices"/>.</summary>
    public IReadOnlyList<DellPciInfo> Pci { get; init; } = [];
    public IReadOnlyList<DellPnpInfo> Pnp { get; init; } = [];
    public IReadOnlyList<DellOperatingSystem> OperatingSystems { get; init; } = [];

    public string DownloadUrl => $"https://{BaseLocation.Trim().TrimEnd('/')}/{Path.TrimStart('/')}";
}

/// <summary>Reference to a per-model catalog listed in CatalogIndexPC.xml.</summary>
public sealed record DellModelCatalogRef(string Path, string? Sha256, string? Md5, string BaseLocation)
{
    public string Url => $"https://{BaseLocation.Trim().TrimEnd('/')}/{Path.TrimStart('/')}";
}

/// <summary>
/// Streaming parsers for Dell's client catalogs. Both the big CatalogPC.xml (schema 2.0, no namespace, ~57 MB UTF-16)
/// and the per-model catalogs from CatalogIndexPC (schema 3.0, namespace "openmanage/cm/dm") are supported; elements
/// are matched by local name only.
/// </summary>
public static class DellCatalog
{
    private static XmlReader CreateReader(Stream stream) => XmlReader.Create(stream, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = true,
        IgnoreComments = true,
    });

    /// <summary>Streams SoftwareComponents, optionally only those supporting <paramref name="systemId"/> (Dell SystemSKU).</summary>
    public static IEnumerable<DellComponent> ParseComponents(Stream stream, string? systemId = null)
    {
        using var reader = CreateReader(stream);
        var baseLocation = "downloads.dell.com";
        reader.MoveToContent();
        if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Manifest")
            baseLocation = reader.GetAttribute("baseLocation") ?? baseLocation;

        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "SoftwareComponent")
            {
                if (XNode.ReadFrom(reader) is XElement el)
                {
                    var component = Map(el, baseLocation);
                    if (systemId is null || component.SystemIds.Contains(systemId, StringComparer.OrdinalIgnoreCase))
                        yield return component;
                }
                continue; // ReadFrom already advanced the reader
            }
            reader.Read();
        }
    }

    /// <summary>Finds the per-model catalog for a SystemSKU in CatalogIndexPC.xml.</summary>
    public static DellModelCatalogRef? FindModelCatalog(Stream indexStream, string systemId)
    {
        using var reader = CreateReader(indexStream);
        var baseLocation = "downloads.dell.com";
        reader.MoveToContent();
        if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "ManifestIndex")
            baseLocation = reader.GetAttribute("baseLocation") ?? baseLocation;

        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "GroupManifest")
            {
                if (XNode.ReadFrom(reader) is XElement g &&
                    Descendants(g, "Model").Any(m => string.Equals((string?)m.Attribute("systemID"), systemId, StringComparison.OrdinalIgnoreCase)))
                {
                    var info = Children(g, "ManifestInformation").FirstOrDefault();
                    var path = (string?)info?.Attribute("path");
                    if (info is not null && !string.IsNullOrWhiteSpace(path))
                        return new DellModelCatalogRef(path, Hash(info, "SHA256"), Hash(info, "MD5"), baseLocation);
                }
                continue;
            }
            reader.Read();
        }
        return null;
    }

    private static DellComponent Map(XElement c, string baseLocation)
    {
        var devices = Children(c, "SupportedDevices").Concat(Children(c, "SupportedDCHDevices"))
            .SelectMany(s => Children(s, "Device")).Select(MapDevice).ToList();
        return new DellComponent
        {
            ReleaseId = (string?)c.Attribute("releaseID") ?? (string?)c.Attribute("packageID") ?? "",
            Name = Display(Children(c, "Name").FirstOrDefault()) ?? "",
            ComponentType = (string?)Children(c, "ComponentType").FirstOrDefault()?.Attribute("value") ?? "",
            Category = Display(Children(c, "Category").FirstOrDefault()),
            VendorVersion = ((string?)c.Attribute("vendorVersion") ?? "").Trim(),
            DellVersion = (string?)c.Attribute("dellVersion"),
            ReleaseDate = OemMatching.ParseDate((string?)c.Attribute("releaseDate")) ?? OemMatching.ParseDate((string?)c.Attribute("dateTime")),
            Path = (string?)c.Attribute("path") ?? "",
            BaseLocation = baseLocation,
            Md5 = (string?)c.Attribute("hashMD5") ?? Hash(c, "MD5"),
            Sha256 = Hash(c, "SHA256"),
            Size = long.TryParse((string?)c.Attribute("size"), out var size) ? size : null,
            Criticality = int.TryParse((string?)Children(c, "Criticality").FirstOrDefault()?.Attribute("value"), out var crit) ? crit : 1,
            InfoUrl = (string?)Children(c, "ImportantInfo").FirstOrDefault()?.Attribute("URL"),
            Description = Display(Children(c, "Description").FirstOrDefault()),
            SystemIds = Descendants(c, "Model").Select(m => (string?)m.Attribute("systemID")).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Devices = devices,
            Pci = devices.SelectMany(d => d.Pci).Distinct().ToList(),
            Pnp = devices.SelectMany(d => d.Pnp).Distinct().ToList(),
            OperatingSystems = Descendants(c, "OperatingSystem")
                .Select(o => new DellOperatingSystem(
                    (string?)o.Attribute("osCode") ?? "",
                    (string?)o.Attribute("osArch"),
                    int.TryParse((string?)o.Attribute("majorVersion"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var major) ? major : 0,
                    Display(o) ?? ""))
                .ToList(),
        };
    }

    private static DellDevice MapDevice(XElement d) => new(
        Empty((string?)d.Attribute("version")),
        (string?)d.Attribute("infType"),
        Children(d, "PCIInfo")
            .Select(p => new DellPciInfo(
                ((string?)p.Attribute("vendorID") ?? "").Trim().ToUpperInvariant(),
                ((string?)p.Attribute("deviceID") ?? "").Trim().ToUpperInvariant(),
                Empty((string?)p.Attribute("subVendorID")),
                Empty((string?)p.Attribute("subDeviceID"))))
            .Where(p => p.VendorId.Length == 4 && p.DeviceId.Length == 4)
            .Distinct().ToList(),
        Children(d, "PnPInfo")
            .Select(p => new DellPnpInfo(
                (Children(p, "PNPID").FirstOrDefault()?.Value ?? "").Trim().ToUpperInvariant(),
                (Children(p, "PnPProductID").FirstOrDefault()?.Value ?? "").Trim().ToUpperInvariant()))
            .Where(p => p.VendorId.Length > 0 && p.ProductId.Length > 0)
            .Distinct().ToList(),
        Children(d, "Generic").Select(g => g.Value.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

    private static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();

    private static IEnumerable<XElement> Children(XElement e, string localName) =>
        e.Elements().Where(x => x.Name.LocalName == localName);

    private static IEnumerable<XElement> Descendants(XElement e, string localName) =>
        e.Descendants().Where(x => x.Name.LocalName == localName);

    private static string? Display(XElement? e)
    {
        if (e is null) return null;
        var displays = Children(e, "Display").ToList();
        var d = displays.FirstOrDefault(x => (string?)x.Attribute("lang") == "en") ?? displays.FirstOrDefault();
        var v = d?.Value.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }

    private static string? Hash(XElement e, string algorithm) =>
        Children(e, "Cryptography").SelectMany(c => Children(c, "Hash"))
            .FirstOrDefault(h => string.Equals((string?)h.Attribute("algorithm"), algorithm, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim();
}
