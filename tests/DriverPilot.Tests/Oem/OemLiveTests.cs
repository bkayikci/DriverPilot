using DriverPilot.Core.Models;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Providers.Oem;
using DriverPilot.Core.Util;
using static DriverPilot.Tests.Oem.OemTestData;

namespace DriverPilot.Tests.Oem;

/// <summary>
/// Smoke tests against the real vendor servers. Excluded from normal runs: dotnet test --filter "Category!=Live".
/// Run with: dotnet test --filter "Category=Live".
/// </summary>
[Trait("Category", "Live")]
public class OemLiveTests
{
    public OemLiveTests()
    {
        AppPaths.DataRoot = Path.Combine(Path.GetTempPath(), "DriverPilot.LiveTests");
    }

    [Fact]
    public async Task Lenovo_ThinkPadX1CarbonGen9_CatalogParses()
    {
        var provider = new LenovoProvider();
        var packages = await provider.LoadPackagesAsync("20XW", windows11: true, Net.SharedHttp, CancellationToken.None);
        Assert.True(packages.Count > 0, "Lenovo 20XW kataloğunda paket bulunamadı");
        Assert.All(packages, p => Assert.False(string.IsNullOrEmpty(p.Version)));

        // Full scan path with an empty device list must not throw.
        var updates = await provider.FindUpdatesAsync(new ScanContext
        {
            System = Sys(OemVendor.Lenovo, "20XW", "N32ET75W (1.51 )"),
            Devices = [],
        }, CancellationToken.None);
        Assert.Contains(updates, u => u.Category == UpdateCategory.Bios);
    }

    [Fact]
    public async Task Hp_EliteBook840G8_ReferenceParses()
    {
        var system = Sys(OemVendor.HP, "880D", "T76 Ver. 01.10.00");
        var reference = await new HpProvider().LoadReferenceAsync("880D", HpProvider.OsVersionCandidates(system), Net.SharedHttp,
            CancellationToken.None);
        Assert.NotNull(reference);
        Assert.True(reference.SoftPaqs.Count > 0, "HP 880D referans dosyasında SoftPaq bulunamadı");
        Assert.True(reference.Devices.Count > 0);

        var updates = await new HpProvider().FindUpdatesAsync(new ScanContext { System = system, Devices = [] }, CancellationToken.None);
        Assert.Contains(updates, u => u.Category == UpdateCategory.Bios);
    }

    [Fact]
    public async Task Dell_Latitude5320_ModelCatalogParses()
    {
        var components = await new DellProvider().LoadComponentsAsync("0A1F", Net.SharedHttp, CancellationToken.None);
        Assert.True(components.Count > 0, "Dell 0A1F model kataloğunda paket bulunamadı");
        Assert.Contains(components, c => c.ComponentType == "BIOS");

        var updates = await new DellProvider { DcuCliPath = null }.FindUpdatesAsync(new ScanContext
        {
            System = Sys(OemVendor.Dell, "0A1F", "1.20.0"),
            Devices = [],
        }, CancellationToken.None);
        Assert.Contains(updates, u => u.Category == UpdateCategory.Bios);
    }

    [Fact]
    public async Task Dell_FullCatalogPc_StreamsAndFiltersBySku()
    {
        var components = await new DellProvider { UseFullCatalogOnly = true }
            .LoadComponentsAsync("0A1F", Net.SharedHttp, CancellationToken.None);
        Assert.True(components.Count > 0, "CatalogPC içinde 0A1F için paket bulunamadı");
    }
}
