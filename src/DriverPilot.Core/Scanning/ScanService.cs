using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Policy;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Scanning;

public sealed record SkippedUpdate(DriverUpdate Update, string Reason);
public sealed record ProviderError(string Provider, string Message);

public sealed class ScanResult
{
    public DateTime GeneratedAt { get; init; } = DateTime.Now;
    public required SystemInfo System { get; init; }
    public required IReadOnlyList<DeviceInfo> Devices { get; init; }
    public List<DriverUpdate> Updates { get; init; } = [];
    public List<SkippedUpdate> Skipped { get; init; } = [];
    public List<ProviderError> Errors { get; init; } = [];
    public List<string> ProvidersUsed { get; init; } = [];

    public IEnumerable<DeviceInfo> ProblemDevices => Devices.Where(d => d.HasProblem);
}

public sealed class ScanService
{
    private readonly IReadOnlyList<IDriverProvider> _providers;
    private readonly UpdatePolicy _policy;

    public ScanService(IEnumerable<IDriverProvider> providers, UpdatePolicy? policy = null)
    {
        _providers = providers.ToList();
        _policy = policy ?? UpdatePolicy.Default;
    }

    public IReadOnlyList<IDriverProvider> Providers => _providers;

    public static ScanContext CreateContext(UpdatePolicy? policy = null)
    {
        Log.Info("Donanım envanteri toplanıyor...");
        var system = SystemInventory.Collect();
        var devices = DeviceInventory.Collect();
        Log.Info($"Sistem: {system.DisplayName}; {devices.Count} aygıt bulundu.");
        return new ScanContext { System = system, Devices = devices, Policy = policy ?? UpdatePolicy.Default };
    }

    public async Task<ScanResult> ScanAsync(ScanContext? context = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        context ??= await Task.Run(() => CreateContext(_policy), ct);
        var result = new ScanResult { System = context.System, Devices = context.Devices };

        var applicable = _providers
            .Where(p => p.IsApplicable(context.System) &&
                        !_policy.DisabledProviders.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();

        // Providers are independent network/COM operations, so run them concurrently.
        var tasks = applicable.Select(async p =>
        {
            progress?.Report($"{p.Name} kontrol ediliyor...");
            try
            {
                var found = await p.FindUpdatesAsync(context, ct);
                return (Provider: p, Updates: found, Error: (string?)null);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Error($"{p.Name} taraması başarısız", ex);
                return (Provider: p, Updates: (IReadOnlyList<DriverUpdate>)[], Error: ex.Message);
            }
        }).ToList();

        foreach (var (provider, updates, error) in await Task.WhenAll(tasks))
        {
            result.ProvidersUsed.Add(provider.Name);
            if (error is not null) result.Errors.Add(new ProviderError(provider.Name, error));
            foreach (var u in updates)
            {
                if (!_policy.IsAllowed(u, out var reason)) { result.Skipped.Add(new SkippedUpdate(u, reason)); continue; }
                if (_policy.IsDeviceExcluded(DeviceIdsFor(u, context))) { result.Skipped.Add(new SkippedUpdate(u, "Donanım kimliği hariç tutulmuş")); continue; }
                result.Updates.Add(u);
            }
        }

        Deduplicate(result.Updates, context);
        result.Updates.Sort((a, b) =>
        {
            var c = b.Severity.CompareTo(a.Severity);
            return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        });
        progress?.Report($"Tarama tamamlandı: {result.Updates.Count} güncelleme.");
        return result;
    }

    /// <summary>
    /// When an OEM catalog and Windows Update offer a driver for the same hardware ID, keep the OEM one
    /// (OEM-customised drivers are what the manufacturer validated for that model).
    /// </summary>
    internal static void Deduplicate(List<DriverUpdate> updates, ScanContext? context = null)
    {
        // Identify the target device of each update: the instance ID when known, otherwise the device that
        // matches its hardware ID. Providers report different hardware IDs for the same device (WU reports the
        // ID it matched, OEMs the most specific one), so comparing raw hardware IDs misses duplicates.
        string? DeviceKey(DriverUpdate u)
        {
            if (!string.IsNullOrEmpty(u.DeviceInstanceId)) return u.DeviceInstanceId;
            if (u.HardwareId is null) return null;
            return context?.FindDevice(u.HardwareId)?.InstanceId ?? "hwid:" + u.HardwareId;
        }

        // Only an *installable* vendor update may replace the Windows Update one; never trade an automatic
        // install for a "visit the vendor page" link.
        var vendorDevices = updates
            .Where(u => u.InstallKind is not (InstallKind.WindowsUpdate or InstallKind.ManualLink))
            .Select(DeviceKey).Where(k => k is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        updates.RemoveAll(u => u.InstallKind == InstallKind.WindowsUpdate &&
                               DeviceKey(u) is { } key && vendorDevices.Contains(key));

        // Same title from the same source listed twice (WU sometimes returns duplicates for multi-function devices).
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        updates.RemoveAll(u => !seen.Add($"{u.Source}|{u.Id}"));
    }

    private static IEnumerable<string> DeviceIdsFor(DriverUpdate u, ScanContext context)
    {
        var device = u.DeviceInstanceId is not null
            ? context.Devices.FirstOrDefault(d => d.InstanceId.Equals(u.DeviceInstanceId, StringComparison.OrdinalIgnoreCase))
            : u.HardwareId is not null ? context.FindDevice(u.HardwareId) : null;
        var ids = new List<string>();
        if (u.HardwareId is not null) ids.Add(u.HardwareId);
        if (device is not null) { ids.AddRange(device.HardwareIds); ids.AddRange(device.CompatibleIds); }
        return ids;
    }
}
