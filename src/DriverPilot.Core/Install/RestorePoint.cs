using System.Management;
using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Install;

public sealed record RestorePointResult(bool Created, string Message);

/// <summary>Creates System Restore checkpoints through the root\default:SystemRestore WMI class.</summary>
public static class RestorePoint
{
    private const int DeviceDriverInstall = 10;
    private const int BeginSystemChange = 100;

    public static RestorePointResult Create(string description)
    {
        if (!Elevation.IsAdministrator)
            return new RestorePointResult(false, "Geri yükleme noktası için yönetici yetkisi gerekiyor.");
        try
        {
            // Windows only allows one restore point per 24h by default; DriverPilot temporarily lifts that
            // limit for its own checkpoint and restores the previous value afterwards.
            using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", true);
            var previous = key.GetValue("SystemRestorePointCreationFrequency");
            key.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);
            try
            {
                using var cls = new ManagementClass(new ManagementScope(@"\\localhost\root\default"),
                    new ManagementPath("SystemRestore"), null);
                using var input = cls.GetMethodParameters("CreateRestorePoint");
                input["Description"] = description;
                input["RestorePointType"] = DeviceDriverInstall;
                input["EventType"] = BeginSystemChange;
                using var output = cls.InvokeMethod("CreateRestorePoint", input, null);
                var rc = Convert.ToUInt32(output?["ReturnValue"] ?? 1u);
                if (rc == 0)
                {
                    Log.Info($"Geri yükleme noktası oluşturuldu: {description}");
                    return new RestorePointResult(true, "Geri yükleme noktası oluşturuldu.");
                }
                var msg = rc == 1058
                    ? "Sistem Geri Yükleme bu diskte kapalı."
                    : $"Geri yükleme noktası oluşturulamadı (kod {rc}).";
                Log.Warn(msg);
                return new RestorePointResult(false, msg);
            }
            finally
            {
                if (previous is null) key.DeleteValue("SystemRestorePointCreationFrequency", false);
                else key.SetValue("SystemRestorePointCreationFrequency", previous, RegistryValueKind.DWord);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Geri yükleme noktası hatası", ex);
            return new RestorePointResult(false, $"Geri yükleme noktası oluşturulamadı: {ex.Message}");
        }
    }
}
