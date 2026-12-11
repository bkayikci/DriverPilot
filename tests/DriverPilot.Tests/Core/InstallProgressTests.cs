using DriverPilot.Core.History;
using DriverPilot.Core.Install;
using DriverPilot.Core.Models;
using DriverPilot.Core.Providers;
using static DriverPilot.Tests.Oem.OemTestData;

namespace DriverPilot.Tests.Core;

public sealed class InstallProgressTests : IDisposable
{
    private readonly string _history = Path.Combine(Path.GetTempPath(), $"dp-history-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_history)) File.Delete(_history);
    }

    [Fact]
    public void DescribesDownloadWithPercent()
    {
        Assert.StartsWith("İndiriliyor: %45 (", new DownloadProgress(45, 100).Describe());
        Assert.StartsWith("İndiriliyor: %100 (", new DownloadProgress(120, 100).Describe());
        Assert.DoesNotContain("%", new DownloadProgress(45, null).Describe());
    }

    [Fact]
    public async Task ReportsEachOutcomeAsSoonAsItIsKnown()
    {
        var a = new DriverUpdate { Title = "A", Source = "Fake" };
        var b = new DriverUpdate { Title = "B", Source = "Fake" };
        var bios = new DriverUpdate { Title = "BIOS", Source = "Fake", Category = UpdateCategory.Bios };
        var reports = new List<InstallProgress>();
        var engine = new InstallEngine([new FakeProvider()], new HistoryStore(_history));

        var report = await engine.InstallAsync([a, b, bios], new ScanContext { System = Sys(OemVendor.HP, "880D"), Devices = [] },
            new InstallOptions { DryRun = true, AllowBios = false }, new ListProgress(reports));

        // BIOS without opt-in: reported first, outside the batch (index 0).
        var skipped = Assert.Single(reports, r => r.Update == bios);
        Assert.Equal(0, skipped.Index);
        Assert.False(skipped.Outcome!.Success);

        // A's outcome arrives before B starts, so the UI can mark A done while B still runs.
        var aDone = reports.FindIndex(r => r.Update == a && r.Outcome is not null);
        var bFirst = reports.FindIndex(r => r.Update == b);
        Assert.True(aDone >= 0 && aDone < bFirst);
        Assert.Contains(reports, r => r.Update == a && r.Message.StartsWith("İndiriliyor: %50", StringComparison.Ordinal));
        Assert.Equal((1, 2), (reports[aDone].Index, reports[aDone].Total));
        Assert.True(reports[aDone].Outcome!.Success);

        Assert.Equal(3, report.Outcomes.Count);
        Assert.Equal(3, reports.Count(r => r.Outcome is not null));
    }

    private sealed class ListProgress(List<InstallProgress> list) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => list.Add(value);
    }

    private sealed class FakeProvider : IDriverProvider
    {
        public string Name => "Fake";
        public bool IsApplicable(SystemInfo system) => true;
        public Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DriverUpdate>>([]);

        public Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
        {
            context.Progress?.Report(new DownloadProgress(50, 100).Describe());
            return Task.FromResult(new ProviderInstallResult(true, false, "Deneme"));
        }
    }
}
