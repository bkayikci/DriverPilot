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
    private const string SystemRestoreKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string SystemRestorePolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore";

    public static RestorePointResult Create(string description)
    {
        if (!Elevation.IsAdministrator)
            return new RestorePointResult(false, "Geri yükleme noktası için yönetici yetkisi gerekiyor.");
        try
        {
            // Windows only allows one restore point per 24h by default; DriverPilot temporarily lifts that
            // limit for its own checkpoint and restores the previous value afterwards.
            using var key = Registry.LocalMachine.CreateSubKey(SystemRestoreKey, true);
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
                var msg = DisabledReason() ?? (rc == 1058
                    ? "Sistem Geri Yükleme bu diskte kapalı."
                    : $"Geri yükleme noktası oluşturulamadı (kod {rc}).");
                Log.Warn($"{msg} (WMI kodu {rc})");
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
            var detail = Describe(ex);
            Log.Warn($"Geri yükleme noktası hatası: {ex.GetType().Name}: {detail}");
            return new RestorePointResult(false, DisabledReason() ?? ExplainHResult(ex.HResult) ?? $"Geri yükleme noktası oluşturulamadı: {detail}");
        }
    }

    /// <summary>Why System Restore is off on this PC, or null when it looks enabled (or the state is unknown).</summary>
    private static string? DisabledReason()
    {
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(SystemRestorePolicyKey);
            using var config = Registry.LocalMachine.OpenSubKey(SystemRestoreKey);
            return DisabledReason(policy?.GetValue("DisableSR"), config?.GetValue("RPSessionInterval"));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Group Policy <c>DisableSR=1</c> turns System Restore off for the whole PC; <c>RPSessionInterval=0</c> is what
    /// Windows writes when System Protection is off on every drive.
    /// </summary>
    internal static string? DisabledReason(object? policyDisableSr, object? rpSessionInterval)
    {
        if (policyDisableSr is int p && p == 1)
            return "Sistem Geri Yükleme grup ilkesiyle kapatılmış; geri yükleme noktası oluşturulamaz.";
        if (rpSessionInterval is int i && i == 0)
            return "Sistem Koruması bu bilgisayarda kapalı; geri yükleme noktası oluşturulamaz. "
                 + "Açmak için: Sistem Özellikleri › Sistem Koruması › C: › Yapılandır.";
        return null;
    }

    /// <summary>Plain-language reason for the HRESULTs System Restore commonly fails with.</summary>
    internal static string? ExplainHResult(int hresult) => unchecked((uint)hresult) switch
    {
        0x80070422 => "Geri yükleme noktası için gereken Windows hizmeti (Birim Gölge Kopyası / Sistem Geri Yükleme) devre dışı; " +
                      "geri yükleme noktası oluşturulamaz.",
        0x80070005 => "Geri yükleme noktası oluşturma izni reddedildi (yönetici yetkisi ya da şirket ilkesi).",
        _ => null,
    };

    /// <summary>COM/WMI errors often have an empty message; fall back to the HRESULT so the log is useful.</summary>
    internal static string Describe(Exception ex)
    {
        var hr = $"0x{ex.HResult:X8}";
        if (ex is ManagementException me) return $"{me.ErrorCode} ({hr})";
        return string.IsNullOrWhiteSpace(ex.Message) ? hr : $"{ex.Message.Trim()} ({hr})";
    }
}
