using System.Xml.Linq;
using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Oem;
using DriverPilot.Core.Util;
using static DriverPilot.Tests.Oem.OemTestData;

namespace DriverPilot.Tests.Oem;

public class LenovoProviderTests
{
    private const string SerialIoUrl = "https://download.lenovo.com/pccbbs/mobiles/n32li04w_2_.xml";
    private const string BiosUrl = "https://download.lenovo.com/pccbbs/mobiles/n32uj36w_2_.xml";

    private static LenovoPackage SerialIo() => LenovoPackage.Parse(ReadFixture("lenovo-n32li04w_2_.xml"), SerialIoUrl, "Motherboard Devices");
    private static LenovoPackage Bios() => LenovoPackage.Parse(ReadFixture("lenovo-n32uj36w_2_.xml"), BiosUrl, "BIOS/UEFI");

    // ThinkPad X1 Carbon Gen 9 (20XW) on Windows 11 with BIOS 1.51.
    private static SystemInfo X1(string bios = "N32ET75W (1.51 )", int build = 26200) => Sys(OemVendor.Lenovo, "20XW", bios, build);

    private static readonly string[] SerialIoIds = [@"ACPI\INT34C5", @"ACPI\VEN_INT&DEV_34C5"];

    [Fact]
    public void ParsesModelCatalog()
    {
        var entries = LenovoPackage.ParseCatalog(ReadFixture("lenovo-20XW_Win11.xml"));
        Assert.Equal(47, entries.Count);
        Assert.Equal("https://download.lenovo.com/pccbbs/mobiles/tbt3wsdkfw3182_2_2_.xml", entries[0].Location);
        Assert.Equal("Product Firmware", entries[0].Category);
        Assert.Equal("f997523cba14978f3a9ec96dfefe89a40596f3401572792a080ac1876af2eb37", entries[0].Sha256);
        Assert.All(entries, e => Assert.Equal(64, e.Sha256?.Length));
    }

    [Fact]
    public void ParsesPackageDescriptor()
    {
        var p = SerialIo();
        Assert.Equal("n32li04w", p.Id);
        Assert.Equal("SIO_N32LI", p.Name);
        Assert.Equal("30.100.2129.8", p.Version);
        Assert.Equal("Intel Serial IO Driver - 10 (1903 or later)/11 (21H2 or later)", p.Title);
        Assert.Equal(new DateTime(2021, 10, 26), p.ReleaseDate);
        Assert.Equal(2, p.Severity);
        Assert.Equal(2, p.PackageType);
        Assert.Equal(3, p.RebootType);
        Assert.Equal([1073742338, 514, 2], p.SuccessCodes);
        Assert.Equal("cmd", p.InstallType);
        Assert.Equal(@"%PACKAGEPATH%\dpinst.exe /s /sa", p.InstallCommand);
        Assert.Equal("n32li04w.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=\"YES\"", p.ExtractCommand);
        Assert.Equal("https://download.lenovo.com/pccbbs/mobiles/n32li04w.exe", p.InstallerUrl);
        Assert.Equal("217E9072A1E3253C514C6EAEF679A2007CE26CF035E9611F6F185708B830C2C1", p.InstallerSha256);
        Assert.Equal(1416352, p.InstallerSize);
        Assert.NotNull(p.Dependencies);
        Assert.NotNull(p.DetectInstall);
        Assert.Equal(UpdateCategory.Driver, LenovoProvider.MapCategory(p));
        Assert.Equal(UpdateCategory.Bios, LenovoProvider.MapCategory(Bios()));
    }

    [Theory]
    [InlineData("30.100.2129.8^", "30.100.2129.8", RuleResult.True)]
    [InlineData("30.100.2129.8^", "30.100.2200.1", RuleResult.True)]
    [InlineData("30.100.2129.8^", "30.100.2020.7", RuleResult.False)]
    [InlineData("^1.5", "1.4", RuleResult.True)]
    [InlineData("^1.5", "1.6", RuleResult.False)]
    [InlineData("1.0^2.0", "1.5.3", RuleResult.True)]
    [InlineData("1.0^2.0", "2.0.1", RuleResult.False)]
    [InlineData("1.2", "1.2.0.0", RuleResult.True)]
    [InlineData("1.2", "1.3", RuleResult.False)]
    [InlineData("0.1^", "10.0.1 (build 7)", RuleResult.True)]
    [InlineData("18362^", "26200", RuleResult.True)]
    [InlineData("1.2$", "1.2", RuleResult.Unknown)]
    [InlineData("1.2^", "v1.2", RuleResult.Unknown)]
    public void VersionPatternMatchesLsuClientSemantics(string pattern, string system, RuleResult expected) =>
        Assert.Equal(expected, LenovoVersionPattern.Test(pattern, system));

    [Fact]
    public void HexVersionPatternsForFirmware()
    {
        var hex = LenovoVersionPattern.Format.Hex;
        Assert.Equal(RuleResult.True, LenovoVersionPattern.Test("0102250A^", "102250A", hex, hex));
        Assert.Equal(RuleResult.True, LenovoVersionPattern.Test("0102250A^", "1022510", hex, hex));
        Assert.Equal(RuleResult.False, LenovoVersionPattern.Test("0102250A^", "1022509", hex, hex));
    }

    [Fact]
    public void OffersDriverWhenInstalledVersionIsOlder()
    {
        var device = Device("Intel Serial IO GPIO Host Controller", SerialIoIds, "30.100.2020.7", new DateTime(2020, 5, 1));
        var updates = new LenovoProvider().SelectUpdates([SerialIo()], X1(), [device]);

        var u = Assert.Single(updates);
        Assert.Equal("lenovo:n32li04w_2_.xml", u.Id);
        Assert.Equal("Lenovo", u.Source);
        Assert.Equal(UpdateCategory.Driver, u.Category);
        Assert.Equal(InstallKind.Executable, u.InstallKind);
        Assert.Equal("30.100.2020.7", u.CurrentVersion);
        Assert.Equal("30.100.2129.8", u.NewVersion);
        Assert.Equal(device.InstanceId, u.DeviceInstanceId);
        Assert.Equal("https://download.lenovo.com/pccbbs/mobiles/n32li04w.exe", u.DownloadUrl);
        Assert.NotNull(u.Sha256);
        Assert.True(u.RebootRequired);
    }

    [Fact]
    public void SkipsDriverWhenAlreadyCurrent()
    {
        var device = Device("Intel Serial IO", SerialIoIds, "30.100.2129.8", new DateTime(2021, 7, 13));
        Assert.Empty(new LenovoProvider().SelectUpdates([SerialIo()], X1(), [device]));
    }

    [Fact]
    public void OffersDriverForDeviceWithoutDriver()
    {
        var device = Device("Unknown device", SerialIoIds, problem: 28);
        Assert.Single(new LenovoProvider().SelectUpdates([SerialIo()], X1(), [device]));
    }

    [Fact]
    public void NotApplicableWithoutHardwareOrOnOtherModel()
    {
        var device = Device("Intel Serial IO", SerialIoIds, "30.100.2020.7", new DateTime(2020, 5, 1));
        var provider = new LenovoProvider();
        Assert.Empty(provider.SelectUpdates([SerialIo()], X1(), []));
        // Unknown OS build => _OS is undeterminable => conservatively not applicable.
        Assert.Empty(provider.SelectUpdates([SerialIo()], X1(build: 0), [device]));
    }

    [Fact]
    public void BiosUpdateRespectsLevelsAndIsCategorizedAsBios()
    {
        var provider = new LenovoProvider();
        var u = Assert.Single(provider.SelectUpdates([Bios()], X1("N32ET75W (1.51 )"), []));
        Assert.Equal(UpdateCategory.Bios, u.Category);
        Assert.Equal("1.78", u.NewVersion);
        Assert.Equal("N32ET75W (1.51 )", u.CurrentVersion);

        // Already on the newest BIOS (ETA2) => the dependency list (up to ETA1) no longer matches.
        Assert.Empty(provider.SelectUpdates([Bios()], X1("N32ETA2W (1.78 )"), []));
        // Another ThinkPad's BIOS never satisfies the N32ET* levels.
        Assert.Empty(provider.SelectUpdates([Bios()], X1("R1BET65W(1.34 )"), []));
    }

    [Fact]
    public void UnsupportedRuleTypesMakePackageNotApplicable()
    {
        var camera = LenovoPackage.Parse(ReadFixture("lenovo-n32cm06w_avc79c3n1_2_.xml"),
            "https://download.lenovo.com/pccbbs/mobiles/n32cm06w_avc79c3n1_2_.xml");
        var device = Device("Camera", [@"USB\VID_174F&PID_2455&REV_0001", @"USB\VID_174F&PID_2455"], "1.0.0.1", new DateTime(2020, 1, 1));
        var evaluator = new LenovoRuleEvaluator(X1(), [device]);
        Assert.Equal(RuleResult.Unknown, evaluator.Evaluate(camera.Dependencies)); // _ExternalDetection
        Assert.Empty(new LenovoProvider().SelectUpdates([camera], X1(), [device]));
    }

    [Fact]
    public void FirmwareRuleComparesUefiRevisionAsHex()
    {
        var battery = LenovoPackage.Parse(ReadFixture("lenovo-n2tbr09w_2_.xml"), "https://download.lenovo.com/pccbbs/mobiles/n2tbr09w_2_.xml");
        const string guid = "{8f7a3473-a9a7-4aef-b4e0-256976c6816a}";
        DeviceInfo Battery(string rev) => Device("Battery firmware", [$@"UEFI\RES_{guid}&REV_{rev}", $@"UEFI\RES_{guid}"], "1.0.0.0");

        Assert.Equal(RuleResult.True, new LenovoRuleEvaluator(X1(), [Battery("102250A")]).Evaluate(battery.DetectInstall));
        Assert.Equal(RuleResult.False, new LenovoRuleEvaluator(X1(), [Battery("1022509")]).Evaluate(battery.DetectInstall));
        Assert.Equal(RuleResult.False, new LenovoRuleEvaluator(X1(), []).Evaluate(battery.DetectInstall));
    }

    [Fact]
    public void LogicOperatorsUseThreeValuedSemantics()
    {
        var ev = new LenovoRuleEvaluator(X1(), []);
        XElement X(string xml) => XElement.Parse(xml);
        Assert.Equal(RuleResult.True, ev.EvaluateNode(X("<Not><_Bios><Level>R1B*</Level></_Bios></Not>")));
        Assert.Equal(RuleResult.False, ev.EvaluateNode(X("<And><_OS><OS>WIN11</OS></_OS><_OS><OS>WIN10</OS></_OS></And>")));
        Assert.Equal(RuleResult.True, ev.EvaluateNode(X("<Or><_Coreq name=\"x\"/><_OS><OS>WIN11</OS></_OS></Or>")));
        Assert.Equal(RuleResult.Unknown, ev.EvaluateNode(X("<And><_Coreq name=\"x\"/><_OS><OS>WIN11</OS></_OS></And>")));
        Assert.Equal(RuleResult.Unknown, ev.EvaluateNode(X("<Not><_RegistryKey><Key>HKLM\\x</Key></_RegistryKey></Not>")));
        Assert.Equal(RuleResult.True, ev.EvaluateNode(X("<_CPUAddressWidth><AddressWidth>64</AddressWidth></_CPUAddressWidth>")));
        Assert.Equal(RuleResult.True, ev.EvaluateNode(X("<_WindowsBuildVersion><Version>22000^</Version></_WindowsBuildVersion>")));
    }

    [Fact]
    public void NewestDuplicatePackageWins()
    {
        var xml = ReadFixture("lenovo-n32li04w_2_.xml");
        var older = LenovoPackage.Parse(xml.Replace("<ReleaseDate>2021-10-26</ReleaseDate>", "<ReleaseDate>2020-01-01</ReleaseDate>")
            .Replace("id=\"n32li04w\"", "id=\"n32li03w\""), "https://download.lenovo.com/pccbbs/mobiles/n32li03w_2_.xml");
        var device = Device("Intel Serial IO", SerialIoIds, "30.100.2020.7", new DateTime(2020, 5, 1));
        var u = Assert.Single(new LenovoProvider().SelectUpdates([older, SerialIo()], X1(), [device]));
        Assert.Equal("lenovo:n32li04w_2_.xml", u.Id);
    }

    [Fact]
    public void SplitsCommandsAndQuotesPackagePathWithSpaces()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DriverPilot.Tests", "lenovo pkg " + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "dpinst.exe"), "");
            File.WriteAllText(Path.Combine(dir, "n32li04w.exe"), "");

            var (exe, args) = LenovoProvider.SplitCommand(@"%PACKAGEPATH%\dpinst.exe /s /sa", dir);
            Assert.Equal(Path.Combine(dir, "dpinst.exe"), exe);
            Assert.Equal("/s /sa", args);

            (exe, args) = LenovoProvider.SplitCommand("n32li04w.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=\"YES\"", dir);
            Assert.Equal(Path.Combine(dir, "n32li04w.exe"), exe);
            Assert.Equal($"/VERYSILENT /DIR=\"{dir}\" /EXTRACT=\"YES\"", args);

            Assert.Null(LenovoProvider.SplitCommand("missing.exe /s", dir).Exe);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MapsExitCodesUsingPackageSuccessCodes()
    {
        var p = SerialIo();
        Assert.True(LenovoProvider.MapLenovoExitCode(new ProcessResult(514, "", "", false), p).Success);
        Assert.True(LenovoProvider.MapLenovoExitCode(new ProcessResult(514, "", "", false), p).RebootRequired); // reboot type 3
        Assert.False(LenovoProvider.MapLenovoExitCode(new ProcessResult(0, "", "", false), p).Success); // dpinst: nothing installed
        Assert.False(LenovoProvider.MapLenovoExitCode(new ProcessResult(-1, "", "", true), p).Success);
    }

    [Fact]
    public async Task DryRunDescribesCommands()
    {
        var device = Device("Intel Serial IO", SerialIoIds, "30.100.2020.7", new DateTime(2020, 5, 1));
        var provider = new LenovoProvider();
        var u = Assert.Single(provider.SelectUpdates([SerialIo()], X1(), [device]));
        var result = await provider.InstallAsync(u, DryRunContext(X1()), CancellationToken.None);
        Assert.True(result.Success);
        Assert.Contains("Deneme modu", result.Message);
        Assert.Contains("dpinst.exe /s /sa", result.Message);
    }

    [Fact]
    public void CatalogUrlsPreferRunningWindows()
    {
        Assert.Equal(["https://download.lenovo.com/catalog/20XW_Win11.xml", "https://download.lenovo.com/catalog/20XW_Win10.xml"],
            LenovoProvider.CatalogUrls("20xw", windows11: true));
        Assert.Equal("https://download.lenovo.com/catalog/20XW_Win10.xml", LenovoProvider.CatalogUrls("20XW", windows11: false)[0]);
    }
}
