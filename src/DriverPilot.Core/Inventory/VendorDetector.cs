using DriverPilot.Core.Models;

namespace DriverPilot.Core.Inventory;

public static class VendorDetector
{
    private static readonly string[] PlaceholderValues =
    [
        "to be filled by o.e.m.", "to be filled by oem", "default string", "system product name",
        "system manufacturer", "o.e.m.", "oem", "not applicable", "none", "123456789", "sku", "all series",
    ];

    public static bool IsPlaceholder(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        PlaceholderValues.Contains(value.Trim().ToLowerInvariant());

    public static OemVendor Normalize(string? manufacturer, string? model = null)
    {
        var m = (manufacturer ?? "").ToLowerInvariant();
        var mo = (model ?? "").ToLowerInvariant();

        if (mo.Contains("virtual machine") || mo.Contains("vmware") || mo.Contains("virtualbox") ||
            m.Contains("vmware") || m.Contains("innotek") || m.Contains("qemu") || m.Contains("xen") ||
            (m.Contains("microsoft") && mo.Contains("virtual")))
            return OemVendor.VirtualMachine;

        if (m.Contains("dell")) return OemVendor.Dell;
        if (m.Contains("hewlett") || m == "hp" || m.StartsWith("hp ") || m.Contains("hp inc")) return OemVendor.HP;
        if (m.Contains("lenovo")) return OemVendor.Lenovo;
        if (m.Contains("microsoft")) return OemVendor.Microsoft;
        if (m.Contains("acer")) return OemVendor.Acer;
        if (m.Contains("asus")) return OemVendor.Asus;
        if (m.Contains("micro-star") || m == "msi" || m.Contains(" msi")) return OemVendor.Msi;
        if (m.Contains("gigabyte")) return OemVendor.Gigabyte;
        if (m.Contains("asrock")) return OemVendor.AsRock;
        if (m.Contains("samsung")) return OemVendor.Samsung;
        if (m.Contains("fujitsu")) return OemVendor.Fujitsu;
        if (m.Contains("toshiba") || m.Contains("dynabook")) return OemVendor.Toshiba;
        return string.IsNullOrWhiteSpace(m) || IsPlaceholder(m) ? OemVendor.Unknown : OemVendor.Other;
    }

    /// <summary>Motherboard vendors that also appear as "manufacturer" on self-built PCs.</summary>
    public static bool IsBoardVendor(OemVendor v) =>
        v is OemVendor.Msi or OemVendor.Gigabyte or OemVendor.AsRock or OemVendor.Asus;

    /// <summary>
    /// Returns the key OEM catalogs are indexed by:
    /// Dell = SystemSKU (4 hex chars), HP = baseboard product (4 hex chars), Lenovo = machine type (first 4 chars of model).
    /// </summary>
    public static string? PlatformId(OemVendor vendor, string? model, string? sku, string? baseBoardProduct)
    {
        switch (vendor)
        {
            case OemVendor.Dell:
                return IsPlaceholder(sku) ? null : sku!.Trim().ToUpperInvariant();
            case OemVendor.HP:
                return IsPlaceholder(baseBoardProduct) ? null : baseBoardProduct!.Trim().ToUpperInvariant();
            case OemVendor.Lenovo:
                if (string.IsNullOrWhiteSpace(model) || model.Trim().Length < 4) return null;
                return model.Trim()[..4].ToUpperInvariant();
            default:
                return null;
        }
    }

    /// <summary>SMBIOS chassis types that indicate a portable device.</summary>
    public static bool IsPortableChassis(IEnumerable<int> chassisTypes) =>
        chassisTypes.Any(t => t is 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32);

    public static GpuVendor GpuVendorFrom(string? name, string? pnpId)
    {
        var id = (pnpId ?? "").ToUpperInvariant();
        if (id.Contains("VEN_10DE")) return GpuVendor.Nvidia;
        if (id.Contains("VEN_1002") || id.Contains("VEN_1022")) return GpuVendor.Amd;
        if (id.Contains("VEN_8086")) return GpuVendor.Intel;
        var n = (name ?? "").ToLowerInvariant();
        if (n.Contains("nvidia")) return GpuVendor.Nvidia;
        if (n.Contains("amd") || n.Contains("radeon")) return GpuVendor.Amd;
        if (n.Contains("intel")) return GpuVendor.Intel;
        if (n.Contains("microsoft")) return GpuVendor.Microsoft;
        return string.IsNullOrEmpty(n) ? GpuVendor.Unknown : GpuVendor.Other;
    }
}
