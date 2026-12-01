using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Inventory;

public static class DeviceInventory
{
    /// <summary>Lists present PnP devices joined with their installed driver information.</summary>
    public static List<DeviceInfo> Collect()
    {
        var drivers = new Dictionary<string, System.Management.ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Wmi.Query(
                     "SELECT DeviceID, InfName, DriverVersion, DriverDate, DriverProviderName, IsSigned FROM Win32_PnPSignedDriver"))
        {
            var id = d.Str("DeviceID");
            if (id is not null) drivers.TryAdd(id, d);
        }

        var result = new List<DeviceInfo>();
        foreach (var e in Wmi.Query(
                     "SELECT DeviceID, Name, PNPClass, ClassGuid, Manufacturer, HardwareID, CompatibleID, Status, ConfigManagerErrorCode, Present FROM Win32_PnPEntity"))
        {
            var id = e.Str("DeviceID");
            if (id is null) continue;
            if (e.Bool("Present") == false) continue;
            drivers.TryGetValue(id, out var drv);
            // Prefer the live PnP state: the WMI driver table can lag minutes behind an install or rollback.
            var live = LiveDriverInfo.Get(id);
            var liveChanged = live is not null && !string.Equals(live.Inf, drv?.Str("InfName"), StringComparison.OrdinalIgnoreCase);
            result.Add(new DeviceInfo
            {
                InstanceId = id,
                Name = e.Str("Name") ?? id,
                ClassName = e.Str("PNPClass"),
                ClassGuid = e.Str("ClassGuid"),
                Manufacturer = e.Str("Manufacturer"),
                HardwareIds = e.StrArray("HardwareID"),
                CompatibleIds = e.StrArray("CompatibleID"),
                Status = e.Str("Status"),
                ProblemCode = e.Int("ConfigManagerErrorCode"),
                DriverInf = live?.Inf ?? drv?.Str("InfName"),
                DriverProvider = live?.Provider ?? drv?.Str("DriverProviderName"),
                DriverVersion = live?.Version ?? drv?.Str("DriverVersion"),
                DriverDate = live?.Date ?? drv?.Date("DriverDate"),
                // Signature state comes only from WMI; unknown when WMI still describes a different package.
                DriverSigned = liveChanged ? null : drv?.Bool("IsSigned"),
            });
        }
        return result.OrderBy(d => d.ClassName).ThenBy(d => d.Name).ToList();
    }

    /// <summary>Devices worth showing to a user (hides software/volume/system plumbing noise).</summary>
    public static bool IsInteresting(DeviceInfo d)
    {
        if (d.HasProblem) return true;
        var cls = d.ClassName ?? "";
        string[] hidden = ["Volume", "VolumeSnapshot", "SoftwareDevice", "SoftwareComponent", "LegacyDriver", "Computer", "Processor", "Printer", "PrintQueue", "WPD"];
        if (hidden.Contains(cls, StringComparer.OrdinalIgnoreCase)) return false;
        if (d.InstanceId.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase)) return false;
        if (d.InstanceId.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase) && !d.UsesThirdPartyPackage) return false;
        return true;
    }
}
