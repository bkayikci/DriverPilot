using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Oem;
using DriverPilot.Core.Util;
using static DriverPilot.Tests.Oem.OemTestData;

namespace DriverPilot.Tests.Oem;

public class HpProviderTests
{
    private static HpReference Reference() => HpReference.Load(FixturePath("hp-880d-ref.xml"));

    // HP EliteBook 840 G8 (platform 880D) on Windows 11 25H2.
    private static SystemInfo EliteBook(string? bios = "T76 Ver. 01.26.01", int build = 26200, string? dv = "25H2") =>
        Sys(OemVendor.HP, "880D", bios, build, dv);

    private static DeviceInfo SerialIo(string? version, DateTime? date, int problem = 0) =>
        Device("Intel(R) Serial IO GPIO Host Controller", [@"ACPI\VEN_INT&DEV_34C5", @"ACPI\INT34C5", @"*INT34C5"], version, date, problem);

    [Fact]
    public void ParsesReferenceFile()
    {
        var r = Reference();
        Assert.Equal("880D", r.SystemId);
        Assert.Equal("25H2", r.DisplayVersion);
        Assert.Equal(6, r.SoftPaqs.Count);
        Assert.Equal(3, r.BiosRules.Count);
        Assert.Contains(r.BiosRules, b => b is { SoftPaqId: "sp175535", Family: "T76" });

        var sp = r.SoftPaqs["sp135756"];
        Assert.Equal("Intel Serial IO Driver", sp.Name);
        Assert.Equal("Driver - Chipset", sp.Category);
        Assert.Equal("30.100.2129.8", sp.Version);
        Assert.Equal("https://ftp.hp.com/pub/softpaq/sp135501-136000/sp135756.exe", sp.Url);
        Assert.Equal("28848B05CFA5B71DC65989BA2D0E5E5CC0CC049A5761DDFB4C0942CB0BA21880", sp.Sha256);
        Assert.Equal("\"InstallCmdWrapper.exe\"", sp.SilentInstall);
        Assert.Equal(new DateTime(2021, 10, 14), sp.DateReleased);

        var bios = r.SoftPaqs["sp175535"];
        Assert.Equal(3, bios.BiosDetails.Count);
        Assert.Contains(bios.BiosDetails, d => d is { Family: "T76", Version: "01.26.01" });

        var dev = Assert.Single(r.Devices, d => d.DeviceId == @"ACPI\INT34C5");
        Assert.Equal("30.100.2129.8", dev.DriverVersion);
        Assert.Equal(["sp135756"], dev.SoftPaqIds);
        Assert.Contains(r.Devices, d => d.DeviceId == @"PCI\VEN_8086&DEV_4626&SUBSYS_896D103C"); // &amp; decoded
    }

    [Fact]
    public void OffersSoftPaqWhenInstalledDriverIsOlder()
    {
        var device = SerialIo("30.100.2020.7", new DateTime(2020, 6, 1));
        var u = Assert.Single(new HpProvider().SelectUpdates(Reference(), EliteBook(), [device]));
        Assert.Equal("hp:sp135756", u.Id);
        Assert.Equal("HP", u.Source);
        Assert.Equal(UpdateCategory.Driver, u.Category);
        Assert.Equal(InstallKind.Executable, u.InstallKind);
        Assert.Equal("30.100.2020.7", u.CurrentVersion);
        Assert.Equal("30.100.2129.8", u.NewVersion);
        Assert.Equal(device.InstanceId, u.DeviceInstanceId);
        Assert.Equal("\"InstallCmdWrapper.exe\"", u.SilentArguments);
        Assert.NotNull(u.Sha256);
    }

    [Fact]
    public void SkipsSoftPaqWhenInstalledDriverIsSameOrNewer()
    {
        var provider = new HpProvider();
        Assert.Empty(provider.SelectUpdates(Reference(), EliteBook(), [SerialIo("30.100.2129.8", new DateTime(2021, 7, 13))]));
        Assert.Empty(provider.SelectUpdates(Reference(), EliteBook(), [SerialIo("30.100.2301.1", new DateTime(2023, 1, 1))]));
    }

    [Fact]
    public void OffersSoftPaqForDeviceWithoutDriver() =>
        Assert.Single(new HpProvider().SelectUpdates(Reference(), EliteBook(), [SerialIo(null, null, problem: 28)]));

    [Fact]
    public void BiosMatchedByFamilyAndVersion()
    {
        var provider = new HpProvider();
        var u = Assert.Single(provider.SelectUpdates(Reference(), EliteBook("T76 Ver. 01.15.00"), []));
        Assert.Equal(UpdateCategory.Bios, u.Category);
        Assert.Equal("01.26.01", u.NewVersion);
        Assert.Equal("T76 Ver. 01.15.00", u.CurrentVersion);
        Assert.Equal("\"HpFirmwareUpdRec.exe\" -r -b -s", u.SilentArguments);

        Assert.Empty(provider.SelectUpdates(Reference(), EliteBook("T76 Ver. 01.26.01"), []));
        Assert.Empty(provider.SelectUpdates(Reference(), EliteBook("S01 Ver. 01.00.00"), []));
        Assert.Empty(provider.SelectUpdates(Reference(), EliteBook(bios: null), []));
    }

    [Fact]
    public void ParsesHpBiosVersionStrings()
    {
        Assert.Equal(("T76", "01.26.01"), HpProvider.ParseBiosVersion("T76 Ver. 01.26.01"));
        Assert.Equal(("S70", "01.05.02"), HpProvider.ParseBiosVersion("S70 Ver. 01.05.02"));
        Assert.Null(HpProvider.ParseBiosVersion("1.12.0"));
    }

    [Fact]
    public void OsVersionCandidatesFallBackToOlderReleases()
    {
        Assert.Equal(["11.0.25h2", "11.0.24h2", "11.0.23h2", "11.0.22h2", "11.0.21h2"],
            HpProvider.OsVersionCandidates(EliteBook()));
        Assert.Equal(["11.0.24h2", "11.0.23h2", "11.0.22h2", "11.0.21h2"],
            HpProvider.OsVersionCandidates(EliteBook(dv: "24H2")));
        Assert.Equal(["10.0.22h2", "10.0.21h2"], HpProvider.OsVersionCandidates(EliteBook(build: 19045, dv: "22H2")));
        Assert.Equal("11.0.26h2", HpProvider.OsVersionCandidates(EliteBook(dv: "26H2"))[0]);
        Assert.Equal("https://hpia.hpcloud.hp.com/ref/880d/880d_64_11.0.25h2.cab", HpProvider.ReferenceUrl("880D", "11.0.25h2"));
    }

    [Theory]
    [InlineData("HPUP.exe", true)]
    [InlineData("\"HPUP.exe\" silent", true)]
    [InlineData("Install2.bat", true)]
    [InlineData("SP149450 -s", true)]
    [InlineData("Setup.exe /s /v/qn", true)]
    [InlineData("Not support", false)]
    [InlineData("None", false)]
    [InlineData("SSD do not support silent install.", false)]
    public void DetectsUsableSilentInstallCommands(string command, bool expected) =>
        Assert.Equal(expected, HpProvider.HasSilentInstall(command));

    [Theory]
    [InlineData("BIOS - System Firmware", UpdateCategory.Bios)]
    [InlineData("Dock - Firmware and Driver", UpdateCategory.Firmware)]
    [InlineData("Firmware", UpdateCategory.Firmware)]
    [InlineData("Driver - Graphics", UpdateCategory.Driver)]
    [InlineData("Software - Security", UpdateCategory.Application)]
    [InlineData("Utility - Tools", UpdateCategory.Utility)]
    public void MapsCategories(string category, UpdateCategory expected) =>
        Assert.Equal(expected, HpProvider.MapCategory(category));

    [Fact]
    public void NormalizesSchemelessUrls()
    {
        Assert.Equal("https://ftp.hp.com/pub/softpaq/sp1.exe", HpReference.NormalizeUrl("ftp.hp.com/pub/softpaq/sp1.exe"));
        Assert.Equal("https://ftp.hp.com/a.exe", HpReference.NormalizeUrl("http://ftp.hp.com/a.exe"));
        Assert.Null(HpReference.NormalizeUrl(" "));
    }

    [Fact]
    public async Task DryRunAndManualOnlySoftPaqs()
    {
        var provider = new HpProvider();
        var u = Assert.Single(provider.SelectUpdates(Reference(), EliteBook(), [SerialIo("30.100.2020.7", new DateTime(2020, 6, 1))]));
        var dry = await provider.InstallAsync(u, DryRunContext(EliteBook()), CancellationToken.None);
        Assert.True(dry.Success);
        Assert.Contains("sp135756.exe", dry.Message);

        var manual = new DriverUpdate { Title = "SSD", InstallKind = InstallKind.ManualLink, SilentArguments = "Not support" };
        var result = await provider.InstallAsync(manual, DryRunContext(EliteBook()), CancellationToken.None);
        Assert.False(result.Success);
    }

    [Fact]
    public void AcceptsExtractionExitCode1168OnlyWithPayload()
    {
        var dir = Directory.CreateTempSubdirectory("dp-hp-extract-").FullName;
        try
        {
            static ProcessResult Exit(int code, bool timedOut = false) => new(code, "", "", timedOut);

            Assert.False(HpProvider.IsExtracted(Exit(0), dir));
            Assert.False(HpProvider.IsExtracted(Exit(1168), dir));

            // Only empty sub folders: the wrapper stopped before writing the payload.
            Directory.CreateDirectory(Path.Combine(dir, "src", "Drivers"));
            Assert.False(HpProvider.IsExtracted(Exit(1168), dir));
            Assert.True(HpProvider.IsExtracted(Exit(0), dir));

            File.WriteAllText(Path.Combine(dir, "install.cmd"), "@echo off");
            Assert.True(HpProvider.IsExtracted(Exit(1168), dir));
            Assert.False(HpProvider.IsExtracted(Exit(1), dir));
            Assert.False(HpProvider.IsExtracted(Exit(1168, timedOut: true), dir));
            Assert.False(HpProvider.IsExtracted(Exit(0), Path.Combine(dir, "missing")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
