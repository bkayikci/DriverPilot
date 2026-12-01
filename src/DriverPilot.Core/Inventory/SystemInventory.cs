using DriverPilot.Core.Models;
using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Inventory;

public static class SystemInventory
{
    public static SystemInfo Collect()
    {
        var cs = Wmi.First("SELECT Manufacturer, Model, SystemSKUNumber, TotalPhysicalMemory FROM Win32_ComputerSystem");
        var csp = Wmi.First("SELECT Name, Version FROM Win32_ComputerSystemProduct");
        var bios = Wmi.First("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
        var board = Wmi.First("SELECT Manufacturer, Product FROM Win32_BaseBoard");
        var os = Wmi.First("SELECT Caption, Version, BuildNumber, OSArchitecture FROM Win32_OperatingSystem");
        var cpu = Wmi.First("SELECT Name FROM Win32_Processor");
        var enclosure = Wmi.First("SELECT ChassisTypes FROM Win32_SystemEnclosure");

        var manufacturer = cs?.Str("Manufacturer") ?? "";
        var model = cs?.Str("Model") ?? "";
        var sku = cs?.Str("SystemSKUNumber");
        var boardMfr = board?.Str("Manufacturer");
        var boardProduct = board?.Str("Product");
        var productVersion = csp?.Str("Version");

        var vendor = VendorDetector.Normalize(manufacturer, model);
        var customBuild =
            vendor == OemVendor.Unknown ||
            (VendorDetector.IsBoardVendor(vendor) && VendorDetector.IsPlaceholder(sku)) ||
            VendorDetector.IsPlaceholder(manufacturer);

        if (vendor == OemVendor.Unknown)
            vendor = VendorDetector.Normalize(boardMfr);

        // Lenovo puts the friendly name ("ThinkPad T14 Gen 3") in Win32_ComputerSystemProduct.Version.
        var productName = vendor == OemVendor.Lenovo && !VendorDetector.IsPlaceholder(productVersion)
            ? productVersion
            : null;

        var chassis = enclosure?.Get("ChassisTypes") is ushort[] ct ? ct.Select(x => (int)x) : [];

        var build = int.TryParse(os?.Str("BuildNumber"), out var b) ? b : Environment.OSVersion.Version.Build;

        return new SystemInfo
        {
            Manufacturer = manufacturer,
            Model = model,
            Vendor = vendor,
            SystemSku = sku,
            ProductVersion = productVersion,
            ProductName = productName,
            PlatformId = VendorDetector.PlatformId(vendor, model, sku, boardProduct),
            BaseBoardManufacturer = boardMfr,
            BaseBoardProduct = boardProduct,
            BiosVersion = bios?.Str("SMBIOSBIOSVersion"),
            BiosReleaseDate = bios?.Date("ReleaseDate"),
            OsCaption = os?.Str("Caption") ?? "Windows",
            OsVersion = os?.Str("Version") ?? Environment.OSVersion.Version.ToString(),
            OsBuild = build,
            OsArchitecture = os?.Str("OSArchitecture") ?? (Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit"),
            OsDisplayVersion = ReadDisplayVersion(),
            CpuName = cpu?.Str("Name") ?? "",
            TotalMemoryBytes = cs?.ULong("TotalPhysicalMemory") ?? 0,
            Gpus = CollectGpus(),
            IsLaptop = VendorDetector.IsPortableChassis(chassis),
            IsCustomBuild = customBuild,
        };
    }

    private static string? ReadDisplayVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("DisplayVersion") as string ?? key?.GetValue("ReleaseId") as string;
        }
        catch { return null; }
    }

    private static List<GpuInfo> CollectGpus() =>
        Wmi.Query("SELECT Name, PNPDeviceID, DriverVersion, DriverDate FROM Win32_VideoController")
            .Select(g => new GpuInfo
            {
                Name = g.Str("Name") ?? "",
                PnpDeviceId = g.Str("PNPDeviceID"),
                DriverVersion = g.Str("DriverVersion"),
                DriverDate = g.Date("DriverDate"),
                Vendor = VendorDetector.GpuVendorFrom(g.Str("Name"), g.Str("PNPDeviceID")),
            })
            .Where(g => g.Vendor != GpuVendor.Microsoft || !g.Name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase))
            .ToList();
}
