using DriverPilot.Core.Models;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Providers.Vendors;

namespace DriverPilot.Tests.Vendors;

public class AmdProviderTests
{
    [Theory]
    [InlineData("B450M MORTAR MAX (MS-7B89)", "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am4/b450.html")]
    [InlineData("ROG STRIX B550-F GAMING", "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am4/b550.html")]
    [InlineData("X670E AORUS MASTER", "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am5/x670.html")]
    [InlineData("B650I AORUS ULTRA", "https://www.amd.com/en/support/downloads/drivers.html/chipsets/am5/b650.html")]
    [InlineData("Z790 AORUS ELITE", null)]
    [InlineData(null, null)]
    public void ChipsetPageUrl_FromBoardName(string? board, string? expected) =>
        Assert.Equal(expected, AmdProvider.ChipsetPageUrl(board));

    [Fact]
    public void ParseChipsetPage_ReadsRevisionAndDate()
    {
        var r = AmdProvider.ParseChipsetPage(VendorFixtures.Read("amd-chipset-b450.html"));
        Assert.NotNull(r);
        Assert.Equal("8.09.28.1124", r.Version);
        Assert.Equal(new DateTime(2026, 10, 21), r.ReleaseDate);
        Assert.Equal("https://drivers.amd.com/drivers/amd_chipset_software_8.09.28.1124.exe", r.DownloadUrl);
    }

    private static DeviceInfo Dev(string name, string hwid, string provider, string version, DateTime date, string cls = "System") => new()
    {
        InstanceId = hwid + "\\1",
        Name = name,
        ClassName = cls,
        HardwareIds = [hwid],
        DriverProvider = provider,
        DriverVersion = version,
        DriverDate = date,
        DriverInf = "oem9.inf",
    };

    // Mirrors the reference machine (MSI B450M MORTAR MAX, Ryzen 5 3500X).
    private static readonly DeviceInfo[] ChipsetDevices =
    [
        Dev("AMD GPIO Controller", @"ACPI\AMDI0030", "Advanced Micro Devices, Inc", "2.2.0.133", new DateTime(2024, 5, 4)),
        Dev("AMD SMBus", @"PCI\VEN_1022&DEV_790B&SUBSYS_7B891462&REV_61", "Advanced Micro Devices, Inc", "5.12.0.38", new DateTime(2022, 9, 15)),
        Dev("AMD PSP 11.0 Device", @"PCI\VEN_1022&DEV_1486&SUBSYS_7B891462", "Advanced Micro Devices Inc.", "4.13.0.0", new DateTime(2020, 6, 3), "SecurityDevices"),
        Dev("AMD Processor", @"ACPI\AuthenticAMD_-_AMD64_Family_23_Model_113", "Microsoft", "10.0.26100.1", new DateTime(2006, 6, 21), "Processor"),
        Dev("NVIDIA GeForce RTX 3060 Ti", @"PCI\VEN_10DE&DEV_2489", "NVIDIA", "32.0.16.1664", new DateTime(2026, 8, 24), "Display"),
    ];

    [Fact]
    public void IsAmdChipsetDevice_FiltersInboxAndNonChipset()
    {
        var chipset = ChipsetDevices.Where(AmdProvider.IsAmdChipsetDevice).Select(d => d.Name).ToList();
        Assert.Equal(["AMD GPIO Controller", "AMD SMBus", "AMD PSP 11.0 Device"], chipset);
    }

    [Fact]
    public void BuildChipsetUpdate_SuggestsWhenPackageIsNewer()
    {
        var release = AmdProvider.ParseChipsetPage(VendorFixtures.Read("amd-chipset-b450.html"));
        var devices = ChipsetDevices.Where(AmdProvider.IsAmdChipsetDevice).ToList();
        var newest = devices.MaxBy(d => d.DriverDate)!;
        var u = AmdProvider.BuildChipsetUpdate(newest, devices, release, AmdProvider.ChipsetPageUrl("B450M MORTAR MAX"));
        Assert.NotNull(u);
        Assert.Equal(InstallKind.ManualLink, u.InstallKind);
        Assert.Equal("8.09.28.1124", u.NewVersion);
        Assert.Equal("2.2.0.133", u.CurrentVersion);
        Assert.EndsWith("/am4/b450.html", u.InfoUrl);
    }

    [Fact]
    public void BuildChipsetUpdate_QuietWhenPackageNotNewer()
    {
        var newest = Dev("AMD GPIO Controller", @"ACPI\AMDI0030", "AMD", "2.2.0.140", new DateTime(2026, 10, 1));
        var release = new AmdChipsetRelease("8.09.28.1124", new DateTime(2026, 10, 21), null);
        Assert.Null(AmdProvider.BuildChipsetUpdate(newest, [newest], release, null));
    }

    [Fact]
    public async Task FindUpdates_OnlyForStaleDrivers_AndOnePerFamily()
    {
        var system = new SystemInfo
        {
            CpuName = "AMD Ryzen 5 3500X 6-Core Processor",
            IsCustomBuild = true,
            BaseBoardProduct = "Z790 BOARD", // no AMD chipset page → no network access needed
            Gpus =
            [
                new GpuInfo { Name = "AMD Radeon RX 6600", Vendor = GpuVendor.Amd, DriverVersion = "31.0.12027.9001", DriverDate = new DateTime(2022, 1, 1) },
                new GpuInfo { Name = "AMD Radeon(TM) Graphics", Vendor = GpuVendor.Amd, DriverVersion = "31.0.12027.9001", DriverDate = new DateTime(2022, 1, 1) },
            ],
        };
        var provider = new AmdProvider { Now = () => new DateTime(2026, 11, 29) };
        var context = new ScanContext { System = system, Devices = ChipsetDevices };
        var updates = await provider.FindUpdatesAsync(context, CancellationToken.None);

        Assert.Equal(2, updates.Count);
        Assert.Single(updates, u => u.Id == "amd-chipset");
        Assert.Single(updates, u => u.Id == "amd-radeon");
        Assert.All(updates, u => Assert.Equal(InstallKind.ManualLink, u.InstallKind));

        // Fresh drivers → nothing.
        var fresh = new AmdProvider { Now = () => new DateTime(2024, 12, 1) };
        var freshSystem = new SystemInfo
        {
            CpuName = system.CpuName, IsCustomBuild = true, BaseBoardProduct = "Z790 BOARD",
            Gpus = [new GpuInfo { Name = "AMD Radeon RX 6600", Vendor = GpuVendor.Amd, DriverDate = new DateTime(2024, 10, 1) }],
        };
        Assert.Empty(await fresh.FindUpdatesAsync(new ScanContext { System = freshSystem, Devices = ChipsetDevices }, CancellationToken.None));
    }
}
