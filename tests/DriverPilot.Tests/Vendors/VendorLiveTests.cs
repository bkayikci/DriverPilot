using DriverPilot.Core.Models;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Providers.Vendors;
using DriverPilot.Core.Scanning;
using Xunit.Abstractions;

namespace DriverPilot.Tests.Vendors;

/// <summary>
/// Hits the real vendor endpoints with this machine's hardware. Run with: dotnet test --filter "Category=Live".
/// Detection only — nothing is downloaded or installed.
/// </summary>
[Trait("Category", "Live")]
public class VendorLiveTests(ITestOutputHelper output)
{
    private static readonly Lazy<ScanContext> Context = new(() => ScanService.CreateContext());

    private void Dump(string provider, IReadOnlyList<DriverUpdate> updates)
    {
        var s = Context.Value.System;
        output.WriteLine($"Sistem: {s.DisplayName}, BIOS {s.BiosVersion} ({s.BiosReleaseDate:yyyy-MM-dd}), CPU {s.CpuName}, build {s.OsBuild}");
        foreach (var g in s.Gpus) output.WriteLine($"GPU: {g.Name} {g.DriverVersion} ({g.DriverDate:yyyy-MM-dd})");
        output.WriteLine($"{provider}: {updates.Count} öneri");
        foreach (var u in updates)
            output.WriteLine($"  [{u.InstallKind}/{u.Category}/{u.Severity}] {u.Title}: {u.CurrentVersion} ({u.CurrentDate:yyyy-MM-dd}) -> " +
                             $"{u.NewVersion} ({u.NewDate:yyyy-MM-dd})\n    indir: {u.DownloadUrl}\n    bilgi: {u.InfoUrl}\n    args: {u.SilentArguments}");
    }

    [Fact]
    public async Task Nvidia_LatestDriverForThisGpu()
    {
        var ctx = Context.Value;
        var gpu = ctx.System.Gpus.FirstOrDefault(NvidiaProvider.IsSupportedGpu);
        if (gpu is null) { output.WriteLine("NVIDIA GeForce GPU yok."); return; }

        output.WriteLine($"Kurulu: {gpu.DriverVersion} => NVIDIA {NvidiaProvider.ToNvidiaVersion(gpu.DriverVersion)}");
        foreach (var branch in new[] { NvidiaDriverBranch.GameReady, NvidiaDriverBranch.Studio })
        {
            var updates = await new NvidiaProvider { Branch = branch }.FindUpdatesAsync(ctx, CancellationToken.None);
            Dump($"NVIDIA {branch}", updates);
            foreach (var u in updates)
            {
                Assert.Equal(InstallKind.Executable, u.InstallKind);
                Assert.True(DriverPilot.Core.Install.Downloader.IsTrusted(new Uri(u.DownloadUrl!)));
            }
        }
    }

    [Fact]
    public async Task Amd_ChipsetAndRadeon()
    {
        var updates = await new AmdProvider().FindUpdatesAsync(Context.Value, CancellationToken.None);
        Dump("AMD", updates);
        Assert.All(updates, u => Assert.Equal(InstallKind.ManualLink, u.InstallKind));
        Assert.True(updates.Count(u => u.Id == "amd-chipset") <= 1);
        Assert.True(updates.Count(u => u.Id == "amd-radeon") <= 1);
    }

    [Fact]
    public async Task Intel_DsaCatalog()
    {
        var ctx = Context.Value;
        var bytes = await VendorHttp.GetBytesAsync(ctx.Http, IntelProvider.CatalogUrl, "intel-dsa-data-en", CancellationToken.None);
        Assert.NotNull(bytes);
        var catalog = IntelDsaCatalog.FromZip(bytes);
        output.WriteLine($"Intel DSA kataloğu: {catalog.Packages.Count} paket, bu sistemin OS kimliği: " +
                         string.Join(",", catalog.MatchingOsIds(ctx.System.OsBuild, true)));
        output.WriteLine($"Intel aygıtı sayısı: {ctx.Devices.Count(IntelProvider.IsIntelDevice)}");
        Dump("Intel", await new IntelProvider().FindUpdatesAsync(ctx, CancellationToken.None));
    }

    [Fact]
    public async Task Motherboard_Bios()
    {
        var ctx = Context.Value;
        var provider = new MotherboardProvider();
        output.WriteLine($"Uygulanabilir: {provider.IsApplicable(ctx.System)} ({ctx.System.BaseBoardManufacturer} / {ctx.System.BaseBoardProduct})");
        if (provider.IsApplicable(ctx.System))
            Dump("Anakart", await provider.FindUpdatesAsync(ctx, CancellationToken.None));
    }

    [Fact]
    public async Task Asus_BiosApi_Smoke()
    {
        var json = await VendorHttp.GetStringAsync(Context.Value.Http,
            string.Format(MotherboardProvider.AsusBiosApi, Uri.EscapeDataString("PRIME B450M-A")), "asus-bios-PRIME B450M-A",
            CancellationToken.None);
        Assert.NotNull(json);
        var latest = MotherboardProvider.ParseAsusBios(json);
        Assert.NotNull(latest);
        output.WriteLine($"ASUS PRIME B450M-A en yeni BIOS: {latest.Version} ({latest.ReleaseDate:yyyy-MM-dd}) {latest.DownloadUrl}");
    }
}
