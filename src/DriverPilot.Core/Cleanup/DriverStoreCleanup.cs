using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Cleanup;

public sealed record ObsoletePackage(DriverPackage Package, DriverPackage Newer, string Reason);

/// <summary>
/// Finds superseded third-party driver packages in the DriverStore: same original INF, same provider and class,
/// not bound to any device, and older than another staged version. This is the same rule Driver Store Explorer
/// uses for "Select Old Drivers". Packages bound to a device are never touched.
/// </summary>
public static class DriverStoreAnalyzer
{
    public static List<ObsoletePackage> FindObsolete(IEnumerable<DriverPackage> packages)
    {
        var result = new List<ObsoletePackage>();
        var groups = packages.GroupBy(p => (
            Inf: p.OriginalName.ToLowerInvariant(),
            Provider: NormalizeProvider(p.Provider),
            Class: p.ClassGuid.ToLowerInvariant()));

        foreach (var g in groups)
        {
            if (g.Count() < 2) continue;
            var newest = g.OrderByDescending(p => p.Date ?? DateTime.MinValue).ThenByDescending(p => p.Version).First();
            // If an older version is the one in use and the newest is unused, keep everything that is in use and
            // only drop unused packages that are older than the version in use.
            var inUse = g.Where(p => p.InUse).ToList();
            var reference = inUse.Count > 0
                ? inUse.OrderByDescending(p => p.Date ?? DateTime.MinValue).ThenByDescending(p => p.Version).First()
                : newest;

            foreach (var p in g)
            {
                if (p.InUse || ReferenceEquals(p, reference) || ReferenceEquals(p, newest)) continue;
                if (IsOlder(p, reference))
                    result.Add(new ObsoletePackage(p, reference, $"{reference.PublishedName} ({reference.Version}) daha yeni ve kullanımda değil"));
            }
        }
        return result.OrderBy(r => r.Package.OriginalName).ToList();
    }

    private static bool IsOlder(DriverPackage a, DriverPackage b)
    {
        if (a.Date is { } da && b.Date is { } db && da != db) return da < db;
        return a.Version < b.Version;
    }

    /// <summary>"Advanced Micro Devices, Inc." and "Advanced Micro Devices, Inc" are the same provider.</summary>
    internal static string NormalizeProvider(string provider) =>
        new string(provider.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray())
            .Replace("corporation", "").Replace("inc", "").Replace("corp", "").Replace("ltd", "");
}

public sealed class DriverStoreCleanupTarget : ICleanupTarget
{
    private List<ObsoletePackage>? _last;

    public string Id => "driverstore";
    public string Name => "Eski sürücü paketleri";
    public string Description => "DriverStore'daki, yerine yenisi kurulmuş ve hiçbir aygıtın kullanmadığı eski sürücü sürümleri.";
    public CleanupRisk Risk => CleanupRisk.Moderate;
    public bool RequiresAdmin => true;
    public bool DefaultSelected => false;

    public IReadOnlyList<ObsoletePackage> LastAnalysis => _last ?? [];

    public async Task<CleanupAnalysis> AnalyzeAsync(CancellationToken ct)
    {
        var packages = await DriverStore.EnumerateAsync(ct);
        _last = DriverStoreAnalyzer.FindObsolete(packages);
        var bytes = _last.Sum(o => EstimateSize(o.Package));
        return new CleanupAnalysis(Id, bytes, _last.Count, $"{packages.Count} üçüncü taraf paket incelendi");
    }

    public async Task<CleanupResult> CleanAsync(bool dryRun, CancellationToken ct)
    {
        if (_last is null) await AnalyzeAsync(ct);
        if (!dryRun && !Elevation.IsAdministrator)
            return new CleanupResult(Id, 0, 0, _last!.Count, dryRun, "Yönetici yetkisi gerekiyor.");

        long freed = 0;
        int deleted = 0, skipped = 0;
        var messages = new List<string>();
        foreach (var o in _last!)
        {
            var size = EstimateSize(o.Package);
            if (dryRun)
            {
                freed += size; deleted++;
                continue;
            }
            var r = await DriverStore.DeleteAsync(o.Package.PublishedName, ct);
            if (r.ExitCode == 0) { freed += size; deleted++; Log.Info($"Silindi: {o.Package}"); }
            else { skipped++; messages.Add($"{o.Package.PublishedName}: {r.StdOut.Trim()}"); }
        }
        _last = null;
        return new CleanupResult(Id, freed, deleted, skipped, dryRun, messages.Count > 0 ? string.Join("; ", messages) : null);
    }

    /// <summary>Size of the package folder in DriverStore\FileRepository (matched by INF name + hash folder).</summary>
    private static long EstimateSize(DriverPackage p)
    {
        try
        {
            var repo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore", "FileRepository");
            var stem = Path.GetFileNameWithoutExtension(p.OriginalName);
            // Folders are named "<inf>_<arch>_<hash>"; we can't map published name → folder without admin APIs,
            // so use the smallest matching folder as a conservative estimate.
            var sizes = Directory.EnumerateDirectories(repo, $"{stem}.inf_*")
                .Select(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length))
                .ToList();
            return sizes.Count > 0 ? sizes.Min() : 0;
        }
        catch { return 0; }
    }
}
