using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Vendors;

namespace DriverPilot.Tests.Vendors;

internal static class VendorFixtures
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Vendors", name));
}

public class NvidiaProviderTests
{
    [Theory]
    [InlineData("32.0.16.1664", "616.64")]
    [InlineData("31.0.15.5222", "552.22")]
    [InlineData("27.21.14.5671", "456.71")]
    [InlineData("32.0.15.9001", "590.01")]
    [InlineData("32.0.16.512", "605.12")] // last group without leading zero is padded to 4 digits
    public void ToNvidiaVersion_TakesLastFiveDigits(string windows, string expected) =>
        Assert.Equal(expected, NvidiaProvider.ToNvidiaVersion(windows));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("616.64")]
    [InlineData("a.b.c.d")]
    public void ToNvidiaVersion_RejectsInvalid(string? windows) => Assert.Null(NvidiaProvider.ToNvidiaVersion(windows));

    [Fact]
    public void ResolveProduct_MatchesDesktopAndLaptopSeries()
    {
        var products = NvidiaProvider.ParseProducts(VendorFixtures.Read("nvidia-lookup-products.xml"));
        var series = NvidiaProvider.ParseSeries(VendorFixtures.Read("nvidia-lookup-series.xml"));

        var desktop = NvidiaProvider.ResolveProduct("NVIDIA GeForce RTX 3060 Ti", products, series, isLaptop: false);
        Assert.NotNull(desktop);
        Assert.Equal(934, desktop.ProductId);
        Assert.Equal(120, desktop.SeriesId);

        // Product names in the list sometimes carry the "NVIDIA " prefix themselves.
        Assert.Equal(1023, NvidiaProvider.ResolveProduct("NVIDIA GeForce RTX 4060", products, series, false)?.ProductId);
        Assert.Equal(940, NvidiaProvider.ResolveProduct("NVIDIA GeForce RTX 3060 Laptop GPU", products, series, true)?.ProductId);

        // Same name in desktop (107) and notebook (111) series → chassis decides.
        Assert.Equal(107, NvidiaProvider.ResolveProduct("NVIDIA GeForce RTX 2060", products, series, false)?.SeriesId);
        Assert.Equal(111, NvidiaProvider.ResolveProduct("NVIDIA GeForce RTX 2060", products, series, true)?.SeriesId);

        Assert.Null(NvidiaProvider.ResolveProduct("NVIDIA GeForce RTX 9999", products, series, false));
    }

    [Fact]
    public void ParseLookup_GameReady_SelectsNewestWhql()
    {
        var releases = NvidiaProvider.ParseLookup(VendorFixtures.Read("nvidia-dml-gameready.json"));
        Assert.Equal(3, releases.Count);
        var latest = NvidiaProvider.SelectLatest(releases, NvidiaDriverBranch.GameReady);
        Assert.NotNull(latest);
        Assert.Equal("621.40", latest.Version);
        Assert.Equal("GeForce Game Ready Driver", latest.Name);
        Assert.Equal(new DateTime(2026, 11, 24), latest.ReleaseDate);
        Assert.StartsWith("https://us.download.nvidia.com/", latest.DownloadUrl);
        Assert.Equal("https://www.nvidia.com/en-us/drivers/details/288689/", latest.DetailsUrl);
        Assert.True(latest.SizeBytes > 1_000_000_000);
        Assert.False(latest.IsStudio);
        // A Game Ready response never yields a Studio driver.
        Assert.Null(NvidiaProvider.SelectLatest(releases, NvidiaDriverBranch.Studio));
    }

    [Fact]
    public void ParseLookup_Studio()
    {
        var releases = NvidiaProvider.ParseLookup(VendorFixtures.Read("nvidia-dml-studio.json"));
        var latest = NvidiaProvider.SelectLatest(releases, NvidiaDriverBranch.Studio);
        Assert.NotNull(latest);
        Assert.Equal("621.40", latest.Version);
        Assert.True(latest.IsStudio);
        Assert.Contains("-nsd-", latest.DownloadUrl);
    }

    [Fact]
    public void ParseLookup_NotFound_ReturnsEmpty() =>
        Assert.Empty(NvidiaProvider.ParseLookup(VendorFixtures.Read("nvidia-dml-notfound.json")));

    [Fact]
    public void BuildUpdate_OnlyWhenNewer()
    {
        var latest = NvidiaProvider.SelectLatest(
            NvidiaProvider.ParseLookup(VendorFixtures.Read("nvidia-dml-gameready.json")), NvidiaDriverBranch.GameReady)!;
        var gpu = new GpuInfo { Name = "NVIDIA GeForce RTX 3060 Ti", DriverVersion = "32.0.16.1664", Vendor = GpuVendor.Nvidia };

        var update = NvidiaProvider.BuildUpdate(gpu, latest, null, NvidiaDriverBranch.GameReady);
        Assert.NotNull(update);
        Assert.Equal(InstallKind.Executable, update.InstallKind);
        Assert.Equal("616.64", update.CurrentVersion);
        Assert.Equal("621.40", update.NewVersion);
        Assert.Equal(NvidiaProvider.SilentArguments, update.SilentArguments);
        Assert.DoesNotContain("-clean", update.SilentArguments);
        Assert.True(DriverPilot.Core.Install.Downloader.IsTrusted(new Uri(update.DownloadUrl!)));

        var current = new GpuInfo { Name = gpu.Name, DriverVersion = "32.0.16.2140", Vendor = GpuVendor.Nvidia };
        Assert.Null(NvidiaProvider.BuildUpdate(current, latest, null, NvidiaDriverBranch.GameReady));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, true, true)]
    [InlineData(3010, true, true)]
    [InlineData(2, false, false)]
    public void MapExitCode(int code, bool success, bool reboot)
    {
        var r = NvidiaProvider.MapExitCode(new DriverPilot.Core.Util.ProcessResult(code, "", "", false));
        Assert.Equal(success, r.Success);
        Assert.Equal(reboot, r.RebootRequired);
    }
}
