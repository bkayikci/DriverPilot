using System.Xml.Linq;
using DriverPilot.Core.Inventory;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Cleanup;

public sealed record GhostDevice(string InstanceId, string Description, string ClassName, string? Manufacturer, bool Removable, string? KeepReason);

/// <summary>
/// "Ghost" devices: hardware that was connected once (old USB sticks, previous monitors, replaced keyboards) and still
/// has a device node. Windows recreates them automatically when the hardware is plugged in again, so removing them is
/// reversible — but only for classes on an allow-list. Bluetooth pairings, audio endpoints, network adapters and
/// system devices are never touched, because "disconnected" can simply mean "switched off".
/// </summary>
public static class GhostDevices
{
    private static readonly HashSet<string> RemovableClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "USB", "USBDevice", "Volume", "DiskDrive", "WPD", "HIDClass", "Keyboard", "Mouse",
        "Monitor", "Ports", "Image", "CDROM", "SmartCardReader",
    };

    // VolumeSnapshot is deliberately absent: shadow-copy nodes belong to System Restore / backups.

    /// <summary>Bluetooth service UUID suffix / enumerators: these nodes represent pairings, keep them.</summary>
    private static readonly string[] BluetoothMarkers = ["BTHENUM", "BTHLE", "BTHHFENUM", "00805F9B34FB", "BTH\\"];

    public static async Task<List<GhostDevice>> EnumerateAsync(CancellationToken ct = default)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"driverpilot-ghost-{Guid.NewGuid():N}.xml");
        try
        {
            await ProcessRunner.RunAsync(ProcessRunner.SystemTool("pnputil.exe"),
                $"/enum-devices /disconnected /format xml /output-file \"{tmp}\"", TimeSpan.FromMinutes(2), ct);
            return File.Exists(tmp) ? Parse(await File.ReadAllTextAsync(tmp, ct)) : [];
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    public static List<GhostDevice> Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        return (doc.Root?.Elements("Device") ?? [])
            .Select(d =>
            {
                var id = (string?)d.Attribute("InstanceId") ?? "";
                var cls = ((string?)d.Element("ClassName") ?? "").Trim();
                var (removable, reason) = Classify(id, cls);
                return new GhostDevice(id, ((string?)d.Element("DeviceDescription") ?? id).Trim(), cls,
                    (string?)d.Element("ManufacturerName"), removable, reason);
            })
            .Where(g => g.InstanceId.Length > 0)
            .OrderByDescending(g => g.Removable).ThenBy(g => g.ClassName).ThenBy(g => g.Description)
            .ToList();
    }

    internal static (bool Removable, string? Reason) Classify(string instanceId, string className)
    {
        if (BluetoothMarkers.Any(m => instanceId.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return (false, "Bluetooth eşleşmesi");
        if (!RemovableClasses.Contains(className))
            return (false, $"{(string.IsNullOrEmpty(className) ? "Sınıfsız" : className)} aygıtları korunur");
        return (true, null);
    }
}

public sealed class GhostDeviceCleanupTarget : ICleanupTarget
{
    private List<GhostDevice>? _last;

    public string Id => "ghost-devices";
    public string Name => "Bağlı olmayan eski aygıtlar";
    public string Description => "Bir kez takılıp artık bağlı olmayan USB bellek, klavye, monitör gibi aygıt kayıtları. Aygıt yeniden takılırsa Windows kaydı otomatik oluşturur. Bluetooth, ses ve ağ aygıtları korunur.";
    public CleanupRisk Risk => CleanupRisk.Advanced;
    public bool RequiresAdmin => true;
    public bool DefaultSelected => false;

    public IReadOnlyList<GhostDevice> LastAnalysis => _last ?? [];

    public async Task<CleanupAnalysis> AnalyzeAsync(CancellationToken ct)
    {
        _last = await GhostDevices.EnumerateAsync(ct);
        var removable = _last.Count(g => g.Removable);
        return new CleanupAnalysis(Id, 0, removable, $"{_last.Count} bağlı olmayan aygıt, {removable} tanesi güvenle kaldırılabilir");
    }

    public async Task<CleanupResult> CleanAsync(bool dryRun, CancellationToken ct)
    {
        // Always re-enumerate: a device that was disconnected at analysis time may have been plugged in since.
        await AnalyzeAsync(ct);
        var targets = _last!.Where(g => g.Removable).ToList();
        if (dryRun) return new CleanupResult(Id, 0, targets.Count, 0, true);
        if (!Elevation.IsAdministrator) return new CleanupResult(Id, 0, 0, targets.Count, false, "Yönetici yetkisi gerekiyor.");

        int removed = 0, failed = 0;
        foreach (var g in targets)
        {
            var r = await DriverStore.RemoveDeviceAsync(g.InstanceId, ct);
            if (r.ExitCode == 0) { removed++; Log.Info($"Eski aygıt kaldırıldı: {g.Description} ({g.InstanceId})"); }
            else { failed++; Log.Warn($"Aygıt kaldırılamadı ({g.InstanceId}): {r.StdOut.Trim()}"); }
        }
        _last = null;
        return new CleanupResult(Id, 0, removed, failed, false, failed > 0 ? $"{failed} aygıt kaldırılamadı" : null);
    }
}
