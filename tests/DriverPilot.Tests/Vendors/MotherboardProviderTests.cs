using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Vendors;

namespace DriverPilot.Tests.Vendors;

public class MotherboardProviderTests
{
    [Theory]
    [InlineData("B450M MORTAR MAX (MS-7B89)", "B450M-MORTAR-MAX")]
    [InlineData("MAG B550 TOMAHAWK (MS-7C91)", "MAG-B550-TOMAHAWK")]
    [InlineData("MPG X570 GAMING PLUS", "MPG-X570-GAMING-PLUS")]
    public void MsiSlug(string product, string expected) => Assert.Equal(expected, MotherboardProvider.MsiSlug(product));

    [Fact]
    public void ParseAsusBios_ReturnsNewestRelease()
    {
        var r = MotherboardProvider.ParseAsusBios(VendorFixtures.Read("asus-getpdbios-prime-b450m-a.json"));
        Assert.NotNull(r);
        Assert.Equal("4645", r.Version);
        Assert.Equal(new DateTime(2026, 2, 2), r.ReleaseDate);
        Assert.StartsWith("https://dlcdnets.asus.com/pub/ASUS/mb/BIOS/PRIME-B450M-A-ASUS-4645.zip", r.DownloadUrl);
        Assert.DoesNotContain(" ", r.DownloadUrl);
        Assert.Equal(64, r.Sha256!.Length);
        Assert.True(DriverPilot.Core.Install.Downloader.IsTrusted(new Uri(r.DownloadUrl!)));
    }

    [Fact]
    public void ParseAsusBios_FailStatus_ReturnsNull() =>
        Assert.Null(MotherboardProvider.ParseAsusBios(VendorFixtures.Read("asus-getpdbios-fail.json")));

    private static SystemInfo Asus(string bios, DateTime date) => new()
    {
        IsCustomBuild = true,
        Vendor = OemVendor.Asus,
        BaseBoardManufacturer = "ASUSTeK COMPUTER INC.",
        BaseBoardProduct = "PRIME B450M-A",
        BiosVersion = bios,
        BiosReleaseDate = date,
    };

    [Fact]
    public void BuildBiosUpdate_ComparesAsusVersions()
    {
        var latest = MotherboardProvider.ParseAsusBios(VendorFixtures.Read("asus-getpdbios-prime-b450m-a.json"))!;

        var u = MotherboardProvider.BuildBiosUpdate(Asus("4622", new DateTime(2024, 11, 14)), latest, "ASUS", "https://www.asus.com/x");
        Assert.NotNull(u);
        Assert.Equal(UpdateCategory.Bios, u.Category);
        Assert.Equal(InstallKind.ManualLink, u.InstallKind);
        Assert.Equal("4622", u.CurrentVersion);
        Assert.Equal("4645", u.NewVersion);
        Assert.Equal("https://www.asus.com/x", u.InfoUrl);

        Assert.Null(MotherboardProvider.BuildBiosUpdate(Asus("4645", new DateTime(2026, 2, 2)), latest, "ASUS", "x"));
    }

    [Fact]
    public void BuildBiosUpdate_DateOnlyForMsi()
    {
        var system = new SystemInfo
        {
            IsCustomBuild = true, Vendor = OemVendor.Msi, BaseBoardManufacturer = "Micro-Star International Co., Ltd.",
            BaseBoardProduct = "B450M MORTAR MAX (MS-7B89)", BiosVersion = "2.H0", BiosReleaseDate = new DateTime(2022, 7, 27),
        };
        var newer = new BoardBiosRelease("7B89vHB", new DateTime(2025, 3, 1), "https://download.msi.com/bos_exe/mb/7B89vHB.zip", null, null);
        var same = newer with { ReleaseDate = new DateTime(2022, 7, 27) };
        Assert.NotNull(MotherboardProvider.BuildBiosUpdate(system, newer, "MSI", "p", compareByDateOnly: true));
        Assert.Null(MotherboardProvider.BuildBiosUpdate(system, same, "MSI", "p", compareByDateOnly: true));
        Assert.Null(MotherboardProvider.BuildBiosUpdate(system, newer with { ReleaseDate = null }, "MSI", "p", compareByDateOnly: true));
    }

    [Fact]
    public void IsApplicable_OnlyForCustomBuildsWithKnownBoardVendor()
    {
        var p = new MotherboardProvider();
        Assert.True(p.IsApplicable(Asus("4622", DateTime.Today)));
        Assert.False(p.IsApplicable(new SystemInfo { IsCustomBuild = false, Vendor = OemVendor.Dell, BaseBoardProduct = "0X8DXD" }));
        Assert.False(p.IsApplicable(new SystemInfo { IsCustomBuild = true, BaseBoardManufacturer = "Supermicro", BaseBoardProduct = "X11" }));
    }

    private static SystemInfo Msi(DateTime? biosDate) => new()
    {
        IsCustomBuild = true, Vendor = OemVendor.Msi, BaseBoardManufacturer = "Micro-Star International Co., Ltd.",
        BaseBoardProduct = "B450M MORTAR MAX (MS-7B89)", BiosVersion = "2.H0", BiosReleaseDate = biosDate,
    };

    private const string Page = "https://www.msi.com/Motherboard/B450M-MORTAR-MAX/support#bios";

    [Fact]
    public void Reminder_OldBios_IsRecommendedManualLinkWithoutNewVersion()
    {
        var u = MotherboardProvider.BuildBiosReminder(Msi(new DateTime(2022, 7, 27)), "MSI", Page, new DateTime(2026, 11, 29));
        Assert.NotNull(u);
        Assert.Equal(UpdateCategory.Bios, u!.Category);
        Assert.Equal(InstallKind.ManualLink, u.InstallKind);
        Assert.Equal(UpdateSeverity.Recommended, u.Severity);
        Assert.Null(u.NewVersion); // never claims a version we could not verify
        Assert.Equal(Page, u.InfoUrl);
        Assert.Contains("4.3 yıllık", u.Description);
        Assert.Contains("M-Flash", u.Description);
    }

    [Fact]
    public void Reminder_AgeThresholds()
    {
        var today = new DateTime(2026, 11, 29);
        Assert.Null(MotherboardProvider.BuildBiosReminder(Msi(today.AddDays(-200)), "MSI", Page, today));
        Assert.Equal(UpdateSeverity.Optional, MotherboardProvider.BuildBiosReminder(Msi(today.AddDays(-400)), "MSI", Page, today)!.Severity);
        Assert.Null(MotherboardProvider.BuildBiosReminder(Msi(null), "MSI", Page, today));
    }

    [Fact]
    public void Reminder_IsNotHiddenByDefaultPolicy_ButInstallableBiosIs()
    {
        var policy = DriverPilot.Core.Policy.UpdatePolicy.Default;
        var reminder = MotherboardProvider.BuildBiosReminder(Msi(new DateTime(2022, 7, 27)), "MSI", Page, new DateTime(2026, 11, 29))!;
        Assert.True(policy.IsAllowed(reminder, out _));
        Assert.False(policy.IsAllowed(new DriverUpdate { Title = "BIOS", Category = UpdateCategory.Bios, InstallKind = InstallKind.OemTool }, out _));
        Assert.False(new DriverPilot.Core.Policy.UpdatePolicy { DisabledProviders = ["Anakart"] }.IsAllowed(reminder, out _));
    }

    [Fact]
    public void BackgroundNotice_OnlyForRecommendedBios()
    {
        var old = MotherboardProvider.BuildBiosReminder(Msi(DateTime.Today.AddYears(-4)), "MSI", Page, DateTime.Today)!;
        var notice = DriverPilot.Core.Scheduling.BackgroundCheck.BiosNoticeFor([old]);
        Assert.NotNull(notice);
        Assert.Contains("yıllık", notice);
        var young = MotherboardProvider.BuildBiosReminder(Msi(DateTime.Today.AddDays(-400)), "MSI", Page, DateTime.Today)!;
        Assert.Null(DriverPilot.Core.Scheduling.BackgroundCheck.BiosNoticeFor([young]));

        var r = new DriverPilot.Core.Scheduling.BackgroundCheckResult(0, 0, 0, false, notice);
        Assert.True(r.ShouldNotify);
        Assert.Equal(notice, r.Message);
    }
}
