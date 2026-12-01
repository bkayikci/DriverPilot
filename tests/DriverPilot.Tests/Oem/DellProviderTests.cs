using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Oem;
using DriverPilot.Core.Util;
using static DriverPilot.Tests.Oem.OemTestData;

namespace DriverPilot.Tests.Oem;

public class DellProviderTests
{
    private static List<DellComponent> ModelCatalog()
    {
        using var s = File.OpenRead(FixturePath("dell-model-0A1F.xml"));
        return DellCatalog.ParseComponents(s, "0A1F").ToList();
    }

    // Latitude 5320 (SystemSKU 0A1F).
    private static SystemInfo Latitude(string? bios = "1.53.0", int build = 26200) => Sys(OemVendor.Dell, "0A1F", bios, build);

    private static DeviceInfo RealtekWifi(string? version, int problem = 0) => Device("Realtek RTL8821CE Wireless LAN",
        [@"PCI\VEN_10EC&DEV_C821&SUBSYS_C82810EC&REV_00", @"PCI\VEN_10EC&DEV_C821&SUBSYS_C82810EC", @"PCI\VEN_10EC&DEV_C821&CC_028000",
         @"PCI\VEN_10EC&DEV_C821"], version, new DateTime(2023, 1, 1), problem);

    private static readonly DellProvider Provider = new() { DcuCliPath = null };

    [Fact]
    public void ParsesSchema3ModelCatalog()
    {
        var all = ModelCatalog();
        Assert.Equal(9, all.Count);

        var wifi = Assert.Single(all, c => c.ReleaseId == "D77YV");
        Assert.Equal("DRVR", wifi.ComponentType);
        Assert.Equal("2024.10.145.0", wifi.VendorVersion);
        Assert.Equal(new DateTime(2026, 4, 14), wifi.ReleaseDate);
        Assert.StartsWith("https://downloads.dell.com/FOLDER", wifi.DownloadUrl);
        Assert.Equal(64, wifi.Sha256?.Length);
        Assert.NotNull(wifi.Md5);
        Assert.Contains(new DellPciInfo("10EC", "C821", "10EC", "C828"), wifi.Pci);
        Assert.Contains(wifi.OperatingSystems, o => o.Display.Contains("Windows 11"));
        Assert.Equal(["0A1F"], wifi.SystemIds);

        var usb = Assert.Single(all, c => c.ReleaseId == "08CKK");
        Assert.Contains(new DellPnpInfo("0BDA", "4014"), usb.Pnp);
        Assert.Empty(usb.Pci);

        Assert.Contains(all, c => c.ComponentType == "BIOS" && c.OperatingSystems.Count == 0);
    }

    [Fact]
    public void ParsesSchema2FullCatalogAndFiltersBySku()
    {
        using (var s = File.OpenRead(FixturePath("dell-catalogpc-sample.xml")))
            Assert.Equal(5, DellCatalog.ParseComponents(s).Count());

        using var s2 = File.OpenRead(FixturePath("dell-catalogpc-sample.xml"));
        var forSku = DellCatalog.ParseComponents(s2, "0a1f").ToList();
        Assert.Equal(3, forSku.Count);
        Assert.All(forSku, c => Assert.NotNull(c.Md5)); // schema 2 carries hashMD5 as an attribute
        Assert.Contains(forSku, c => c.ComponentType == "BIOS");
        Assert.Contains(forSku, c => c.Pci.Count > 0);
    }

    [Fact]
    public void FindsModelCatalogInIndex()
    {
        using var s = File.OpenRead(FixturePath("dell-catalog-index.xml"));
        var model = DellCatalog.FindModelCatalog(s, "0A1F");
        Assert.NotNull(model);
        Assert.Equal("FOLDER15282271M/1/Latitude_0A1F.cab", model.Path);
        Assert.Equal("https://downloads.dell.com/FOLDER15282271M/1/Latitude_0A1F.cab", model.Url);
        Assert.Equal("57e536065638372e8708ffe3031e117a61953b8cd046c083bed735834ea8450b", model.Sha256);

        using var s2 = File.OpenRead(FixturePath("dell-catalog-index.xml"));
        Assert.Null(DellCatalog.FindModelCatalog(s2, "FFFF"));
    }

    [Fact]
    public void OffersNewestMatchingDriverWhenInstalledIsOlder()
    {
        var device = RealtekWifi("2024.10.139.3");
        var u = Assert.Single(Provider.SelectUpdates(ModelCatalog(), Latitude(), [device]));
        Assert.Equal("dell:D77YV", u.Id); // newer than RK3G3 which matches the same device
        Assert.Equal("Dell", u.Source);
        Assert.Equal(UpdateCategory.Driver, u.Category);
        Assert.Equal(InstallKind.Executable, u.InstallKind);
        Assert.Equal("2024.10.139.3", u.CurrentVersion);
        Assert.Equal("2024.10.145.0", u.NewVersion);
        Assert.Equal(device.InstanceId, u.DeviceInstanceId);
        Assert.NotNull(u.Sha256);
    }

    [Fact]
    public void DchEntriesUsePerInfVersionAndGenericHardwareIds()
    {
        // D77YV ships the Bluetooth INF 16.4033.2312.2502 for USB\VID_0BDA&PID_C829 (a <Generic> entry), while the
        // package's vendorVersion is the Wi-Fi version 2024.10.145.0.
        var bt = Device("Realtek Bluetooth Adapter", [@"USB\VID_0BDA&PID_C829&REV_0000", @"USB\VID_0BDA&PID_C829"], "1.10.1100.3000");
        var u = Assert.Single(Provider.SelectUpdates(ModelCatalog(), Latitude(), [bt]));
        Assert.Equal("dell:D77YV", u.Id);
        Assert.Equal("16.4033.2312.2502", u.NewVersion);
        Assert.Empty(Provider.SelectUpdates(ModelCatalog(), Latitude(),
            [Device("Realtek Bluetooth Adapter", [@"USB\VID_0BDA&PID_C829"], "16.4033.2312.2502")]));
    }

    [Fact]
    public void SkipsDriverWhenCurrentOrSubsystemDiffers()
    {
        Assert.Empty(Provider.SelectUpdates(ModelCatalog(), Latitude(), [RealtekWifi("2024.10.145.0")]));
        var otherSubsystem = Device("Wi-Fi", [@"PCI\VEN_10EC&DEV_C821&SUBSYS_12345678&REV_00", @"PCI\VEN_10EC&DEV_C821"], "2020.1.1.1");
        Assert.Empty(Provider.SelectUpdates(ModelCatalog(), Latitude(), [otherSubsystem]));
    }

    [Fact]
    public void MatchesVendorDeviceOnlyEntriesAndMissingDrivers()
    {
        var serialIo = Device("Serial IO", [@"PCI\VEN_8086&DEV_06AB&SUBSYS_0A1F1028&REV_00", @"PCI\VEN_8086&DEV_06AB"], "30.100.1900.1");
        var u = Assert.Single(Provider.SelectUpdates(ModelCatalog(), Latitude(), [serialIo]));
        Assert.Equal("dell:WNJ1N", u.Id);

        var missing = Device("Serial IO", [@"PCI\VEN_8086&DEV_06AB&REV_00", @"PCI\VEN_8086&DEV_06AB"], problem: 28);
        Assert.Single(Provider.SelectUpdates(ModelCatalog(), Latitude(), [missing]));
    }

    [Fact]
    public void FiltersByOperatingSystem()
    {
        // 08CKK (Realtek USB audio) lists Windows 7/8.1/10 only.
        var usbAudio = Device("USB Audio", [@"USB\VID_0BDA&PID_4014&REV_0001", @"USB\VID_0BDA&PID_4014"], problem: 28);
        Assert.Empty(Provider.SelectUpdates(ModelCatalog(), Latitude(), [usbAudio]));
        var u = Assert.Single(Provider.SelectUpdates(ModelCatalog(), Latitude(build: 19045), [usbAudio]));
        Assert.Equal("dell:08CKK", u.Id);
    }

    [Fact]
    public void BiosUsesNewestPackageAndSmbiosVersion()
    {
        var u = Assert.Single(Provider.SelectUpdates(ModelCatalog(), Latitude("1.50.0"), []));
        Assert.Equal(UpdateCategory.Bios, u.Category);
        Assert.Equal("dell:H7VD4", u.Id);
        Assert.Equal("1.53.0", u.NewVersion);
        Assert.Empty(Provider.SelectUpdates(ModelCatalog(), Latitude("1.53.0"), []));
        Assert.Empty(Provider.SelectUpdates(ModelCatalog(), Latitude(null), []));
    }

    [Theory]
    [InlineData("1.53.0", "1.50.0", true)]
    [InlineData("1.53.0", "1.53.0", false)]
    [InlineData("1.9.0", "1.10.0", false)]
    [InlineData("A07", "A05", true)]
    [InlineData("A07", "1.2.0", false)]
    [InlineData("1.2.0", "A05", false)]
    public void ComparesBiosVersions(string candidate, string installed, bool expected) =>
        Assert.Equal(expected, DellProvider.IsNewerBios(candidate, installed));

    [Fact]
    public void NeverOffersFirmwareOrApplications()
    {
        var updates = Provider.SelectUpdates(ModelCatalog(), Latitude("1.53.0"),
            [RealtekWifi("2024.10.145.0"), Device("NVMe", [@"PCI\VEN_1179&DEV_0001"], "1.0.0.0")]);
        Assert.DoesNotContain(updates, u => u.Id is "dell:JRPNT" or "dell:7GDKC");
    }

    [Fact]
    public async Task UsesDellCommandUpdateForBiosWhenInstalled()
    {
        var provider = new DellProvider { DcuCliPath = @"C:\Program Files\Dell\CommandUpdate\dcu-cli.exe" };
        var bios = Assert.Single(provider.SelectUpdates(ModelCatalog(), Latitude("1.50.0"), []));
        Assert.Equal(InstallKind.OemTool, bios.InstallKind);
        var driver = Assert.Single(provider.SelectUpdates(ModelCatalog(), Latitude(), [RealtekWifi("2024.10.139.3")]));
        Assert.Equal(InstallKind.Executable, driver.InstallKind);

        var dry = await Provider.InstallAsync(driver, DryRunContext(Latitude()), CancellationToken.None);
        Assert.True(dry.Success);
        Assert.Contains("/s /l=", dry.Message);
    }

    [Fact]
    public void MapsDupAndDcuExitCodes()
    {
        static ProcessResult R(int code) => new(code, "", "", false);
        Assert.True(DellProvider.MapDupExitCode(R(0)) is { Success: true, RebootRequired: false });
        Assert.True(DellProvider.MapDupExitCode(R(2)) is { Success: true, RebootRequired: true });
        Assert.True(DellProvider.MapDupExitCode(R(6)) is { Success: true, RebootRequired: true });
        Assert.False(DellProvider.MapDupExitCode(R(3)).Success);
        Assert.False(DellProvider.MapDupExitCode(R(8)).Success);
        Assert.True(DellProvider.MapDcuExitCode(R(1)) is { Success: true, RebootRequired: true });
        Assert.False(DellProvider.MapDcuExitCode(R(500)).Success);
    }

    [Fact]
    public void OemProvidersAreOnlyApplicableOnTheirOwnVendor()
    {
        var all = OemProviders.All();
        Assert.Equal(["Lenovo", "HP", "Dell"], all.Select(p => p.Name));
        var msi = Sys(OemVendor.Msi, null);
        Assert.All(all, p => Assert.False(p.IsApplicable(msi)));
        Assert.True(all[2].IsApplicable(Latitude()));
        Assert.False(all[2].IsApplicable(Sys(OemVendor.Dell, null)));
    }
}
