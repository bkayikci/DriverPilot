namespace DriverPilot.Core.Models;

public enum OemVendor
{
    Unknown,
    Dell,
    HP,
    Lenovo,
    Microsoft,
    Acer,
    Asus,
    Msi,
    Gigabyte,
    AsRock,
    Samsung,
    Fujitsu,
    Toshiba,
    VirtualMachine,
    Other,
}

public sealed class GpuInfo
{
    public string Name { get; init; } = "";
    public string? PnpDeviceId { get; init; }
    public string? DriverVersion { get; init; }
    public DateTime? DriverDate { get; init; }
    public GpuVendor Vendor { get; init; }
}

public enum GpuVendor { Unknown, Nvidia, Amd, Intel, Microsoft, Other }

public sealed class SystemInfo
{
    public string Manufacturer { get; init; } = "";
    public string Model { get; init; } = "";
    public OemVendor Vendor { get; init; }

    /// <summary>Vendor-specific platform key used by OEM catalogs
    /// (Dell: SystemSKU, HP: baseboard product id, Lenovo: 4-char machine type).</summary>
    public string? PlatformId { get; init; }
    public string? SystemSku { get; init; }
    public string? ProductVersion { get; init; }
    public string? ProductName { get; init; }

    public string? BaseBoardManufacturer { get; init; }
    public string? BaseBoardProduct { get; init; }

    public string? BiosVersion { get; init; }
    public DateTime? BiosReleaseDate { get; init; }

    public string OsCaption { get; init; } = "";
    public string OsVersion { get; init; } = "";
    public int OsBuild { get; init; }
    public string OsArchitecture { get; init; } = "";
    /// <summary>Windows display version such as 24H2 / 25H2.</summary>
    public string? OsDisplayVersion { get; init; }

    public string CpuName { get; init; } = "";
    public ulong TotalMemoryBytes { get; init; }
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];

    public bool IsLaptop { get; init; }
    /// <summary>True when the machine is a self-built PC (generic SMBIOS data, motherboard vendor as manufacturer).</summary>
    public bool IsCustomBuild { get; init; }
    public bool IsVirtualMachine => Vendor == OemVendor.VirtualMachine;

    public string ComputerName { get; init; } = Environment.MachineName;

    public string DisplayName => IsCustomBuild && !string.IsNullOrWhiteSpace(BaseBoardProduct)
        ? $"{ShortVendor} {BaseBoardProduct} (toplama PC)"
        : $"{ShortVendor} {ProductName ?? Model}".Trim();

    /// <summary>Short brand name ("MSI" instead of "Micro-Star International Co., Ltd.").</summary>
    public string ShortVendor => Vendor switch
    {
        OemVendor.Dell => "Dell",
        OemVendor.HP => "HP",
        OemVendor.Lenovo => "Lenovo",
        OemVendor.Microsoft => "Microsoft",
        OemVendor.Acer => "Acer",
        OemVendor.Asus => "ASUS",
        OemVendor.Msi => "MSI",
        OemVendor.Gigabyte => "Gigabyte",
        OemVendor.AsRock => "ASRock",
        OemVendor.Samsung => "Samsung",
        OemVendor.Fujitsu => "Fujitsu",
        OemVendor.Toshiba => "Toshiba/Dynabook",
        _ => IsCustomBuild ? BaseBoardManufacturer ?? Manufacturer : Manufacturer,
    };

    public bool IsWindows11 => OsBuild >= 22000;
}
