using System.IO.Compression;
using System.Text;
using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Vendors;

namespace DriverPilot.Tests.Vendors;

public class IntelProviderTests
{
    private static IntelDsaCatalog Catalog() => IntelDsaCatalog.Parse(
        VendorFixtures.Read("intel-dsa-swcfg.json"),
        VendorFixtures.Read("intel-dsa-os.json"));

    private static readonly SystemInfo Win11 = new()
    {
        OsBuild = 26200, OsArchitecture = "64-bit", IsCustomBuild = true, Manufacturer = "Micro-Star International Co., Ltd.",
    };

    private static DeviceInfo Dev(string name, string cls, string version, params string[] hwids) => new()
    {
        InstanceId = hwids[0] + "\\4&1",
        Name = name,
        ClassName = cls,
        HardwareIds = hwids,
        DriverVersion = version,
        DriverDate = new DateTime(2024, 1, 1),
    };

    private static DeviceInfo Uhd630(string version) => Dev("Intel(R) UHD Graphics 630", "Display", version,
        @"PCI\VEN_8086&DEV_3E92&SUBSYS_86941043&REV_00", @"PCI\VEN_8086&DEV_3E92&SUBSYS_86941043", @"PCI\VEN_8086&DEV_3E92&CC_030000");

    private static DeviceInfo Ax210(string version) => Dev("Intel(R) Wi-Fi 6E AX210 160MHz", "Net", version,
        @"PCI\VEN_8086&DEV_2725&SUBSYS_00248086&REV_1A", @"PCI\VEN_8086&DEV_2725&SUBSYS_00248086");

    [Fact]
    public void Catalog_ParsesPackagesAndOs()
    {
        var c = Catalog();
        Assert.Equal(6, c.Packages.Count);
        Assert.Equal(["windows-11-25h2-64"], c.MatchingOsIds(26200, true));
        Assert.Equal(["windows-11-24h2-64"], c.MatchingOsIds(26100, true));
        var wifi = c.Packages.Single(p => p.Id == 929786);
        Assert.Equal("https://downloadmirror.intel.com/929786/WiFi-24.80.0-Driver64-Win10-Win11.exe", wifi.Files[0].Url);
        Assert.Equal("Wireless", wifi.Components[0].Category);
        Assert.Equal("24.80.0.2", wifi.Components[0].Version);
    }

    [Fact]
    public void Catalog_FromZip_ReadsJsonEntriesOnly()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                w.Write(content);
            }
            Add("software-configurations.json", VendorFixtures.Read("intel-dsa-swcfg.json"));
            Add("os.json", VendorFixtures.Read("intel-dsa-os.json"));
            Add("DSARules.dll", "not a dll");
        }
        Assert.Equal(6, IntelDsaCatalog.FromZip(ms.ToArray()).Packages.Count);
    }

    [Theory]
    [InlineData("VEN_8086&DEV_02F0&SUBSYS_*8086", @"PCI\VEN_8086&DEV_02F0&SUBSYS_00748086&REV_00", true)]
    [InlineData("VEN_8086&DEV_02F0&SUBSYS_*8086", @"PCI\VEN_8086&DEV_02F0&SUBSYS_00741028&REV_00", false)]
    [InlineData("VEN_8086&DEV_3E92", @"PCI\VEN_8086&DEV_3E92&SUBSYS_86941043", true)]
    [InlineData("VEN_8086&DEV_3E9", @"PCI\VEN_8086&DEV_3E92", false)]
    [InlineData("VID_8087&PID_0026", @"USB\VID_8087&PID_0026&REV_0002", true)]
    public void DetectionValues_MatchHardwareIds(string detection, string hwid, bool expected) =>
        Assert.Equal(expected, IntelProvider.DetectionRegex(detection).IsMatch(IntelProvider.StripBus(hwid)));

    [Theory]
    [InlineData("31.0.101.2115", "27.20.100.9168", "X.X.O.O", 1)]
    [InlineData("31.0.101.2115", "30.0.101.2115", "X.X.O.O", 0)]
    [InlineData("15.40.1.4256", "10.18.15.4256", "X.X.X.O", 0)]
    [InlineData("24.80.0.2", "23.60.1.2", null, 1)]
    public void CompareMasked(string a, string b, string? mask, int sign) =>
        Assert.Equal(sign, Math.Sign(IntelProvider.CompareMasked(DriverVersion.Parse(a), DriverVersion.Parse(b), mask)));

    [Fact]
    public void Evaluate_OffersNewerGraphicsAndWifi()
    {
        var updates = IntelProvider.Evaluate(Catalog(), Win11, [Uhd630("31.0.101.2111"), Ax210("23.60.1.2")]);
        Assert.Equal(2, updates.Count);

        var gfx = updates.Single(u => u.Id == "intel-929187"); // newest package wins over the older 6th-gen package
        Assert.Equal("31.0.101.2145", gfx.NewVersion);
        Assert.Equal("31.0.101.2111", gfx.CurrentVersion);
        Assert.Equal(InstallKind.ManualLink, gfx.InstallKind); // Intel: AllowSilentInstallation=false
        Assert.StartsWith("https://www.intel.com/content/www/us/en/download/", gfx.InfoUrl);
        Assert.StartsWith("https://downloadmirror.intel.com/", gfx.DownloadUrl);
        Assert.Equal(UpdateSeverity.Recommended, gfx.Severity);

        var wifi = updates.Single(u => u.Id == "intel-929786");
        Assert.Equal("24.80.0.2", wifi.NewVersion);
    }

    [Fact]
    public void Evaluate_NothingWhenCurrentOrNewer()
    {
        Assert.Empty(IntelProvider.Evaluate(Catalog(), Win11, [Uhd630("31.0.101.2145"), Ax210("24.90.0.4")]));
    }

    [Fact]
    public void Evaluate_RespectsOperatingSystem()
    {
        // The Wi-Fi package only lists 64-bit ids; the 7th-10th gen graphics package also lists Windows 10 32-bit.
        var win10x86 = new SystemInfo { OsBuild = 19045, OsArchitecture = "32-bit", IsCustomBuild = true };
        var x86 = IntelProvider.Evaluate(Catalog(), win10x86, [Uhd630("31.0.101.2111"), Ax210("23.60.1.2")]);
        Assert.Equal(["intel-929187"], x86.Select(u => u.Id));
        // Windows 10 22H2 x64 is listed for the Wi-Fi package.
        var win10 = new SystemInfo { OsBuild = 19045, OsArchitecture = "64-bit", IsCustomBuild = true };
        Assert.Contains(IntelProvider.Evaluate(Catalog(), win10, [Ax210("23.60.1.2")]), u => u.Id == "intel-929786");
    }

    [Fact]
    public void Evaluate_OptionalOnBrandPcs()
    {
        var oem = new SystemInfo { OsBuild = 26200, OsArchitecture = "64-bit", IsCustomBuild = false, Manufacturer = "Dell Inc." };
        var u = Assert.Single(IntelProvider.Evaluate(Catalog(), oem, [Uhd630("31.0.101.2111")]));
        Assert.Equal(UpdateSeverity.Optional, u.Severity);
    }

    [Fact]
    public void Evaluate_IgnoresNonIntelDevices()
    {
        var nvidia = Dev("NVIDIA GeForce RTX 3060 Ti", "Display", "32.0.16.1664", @"PCI\VEN_10DE&DEV_2489&SUBSYS_88221462");
        Assert.False(IntelProvider.IsIntelDevice(nvidia));
        Assert.Empty(IntelProvider.Evaluate(Catalog(), Win11, [nvidia]));
    }
}
