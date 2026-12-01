using DriverPilot.Core.Models;
using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Bios;

/// <summary>
/// The user-visible effect of BIOS settings, read from Windows (no admin needed). A BIOS update resets every setting
/// to defaults, so a snapshot taken before the update tells the user exactly what to set again afterwards.
/// </summary>
public sealed class BiosSettingsSnapshot
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string? Reason { get; init; }
    public string? BiosVersion { get; init; }
    public DateTime? BiosDate { get; init; }
    /// <summary>Configured memory speed (MT/s, slowest module). Reflects XMP/EXPO or a manual DRAM frequency.</summary>
    public int? RamSpeedMts { get; init; }
    /// <summary>Highest effective CPU clock seen over a short sample (MHz). Approximate; reflects a manual ratio.</summary>
    public int? CpuMhz { get; init; }
    public bool? SecureBoot { get; init; }
    public bool? Tpm { get; init; }
    /// <summary>SVM / VT-x enabled in firmware (or a hypervisor is running, which implies it).</summary>
    public bool? Virtualization { get; init; }
}

public sealed record BiosSettingChange(string Setting, string Before, string After, string Hint, bool Important);

public static class BiosSettings
{
    private const int MaxSnapshots = 20;

    public static string StoreFile
    {
        get
        {
            Directory.CreateDirectory(AppPaths.UserRoot);
            return Path.Combine(AppPaths.UserRoot, "bios-settings.json");
        }
    }

    /// <summary>Reads the current state. Every value is optional: anything that cannot be read stays null.</summary>
    public static BiosSettingsSnapshot Capture(SystemInfo? system, string? reason)
    {
        int? ram = null, cpu = null;
        bool? secureBoot = null, tpm = null, virt = null;
        try
        {
            var speeds = Wmi.Query("SELECT ConfiguredClockSpeed FROM Win32_PhysicalMemory")
                .Select(m => m.Int("ConfiguredClockSpeed")).Where(s => s > 0).ToList();
            if (speeds.Count > 0) ram = speeds.Min();
        }
        catch (Exception ex) { Log.Debug($"RAM hızı okunamadı: {ex.Message}"); }
        try { cpu = MeasureCpuMhz(); }
        catch (Exception ex) { Log.Debug($"İşlemci hızı okunamadı: {ex.Message}"); }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key?.GetValue("UEFISecureBootEnabled") is int sb) secureBoot = sb == 1;
        }
        catch (Exception ex) { Log.Debug($"Secure Boot okunamadı: {ex.Message}"); }
        try
        {
            tpm = Wmi.Query("SELECT PNPDeviceID, Status FROM Win32_PnPEntity WHERE PNPClass = 'SecurityDevices'")
                .Any(d => d.Str("PNPDeviceID")?.StartsWith(@"ACPI\MSFT0101", StringComparison.OrdinalIgnoreCase) == true &&
                          string.Equals(d.Str("Status"), "OK", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) { Log.Debug($"TPM okunamadı: {ex.Message}"); }
        try
        {
            var firmware = Wmi.First("SELECT VirtualizationFirmwareEnabled FROM Win32_Processor")?.Bool("VirtualizationFirmwareEnabled");
            var hypervisor = Wmi.First("SELECT HypervisorPresent FROM Win32_ComputerSystem")?.Bool("HypervisorPresent");
            // With Hyper-V/VBS running the firmware flag reads false, but a running hypervisor proves SVM/VT-x is on.
            virt = hypervisor == true || firmware == true ? true : firmware;
        }
        catch (Exception ex) { Log.Debug($"Sanallaştırma okunamadı: {ex.Message}"); }

        return new BiosSettingsSnapshot
        {
            Reason = reason,
            BiosVersion = system?.BiosVersion,
            BiosDate = system?.BiosReleaseDate,
            RamSpeedMts = ram,
            CpuMhz = cpu,
            SecureBoot = secureBoot,
            Tpm = tpm,
            Virtualization = virt,
        };
    }

    /// <summary>Effective clock = processor frequency × % processor performance; max over ~1.5 s.</summary>
    private static int? MeasureCpuMhz()
    {
        int? best = null;
        for (var i = 0; i < 10; i++)
        {
            var p = Wmi.First("SELECT ProcessorFrequency, PercentProcessorPerformance FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name = '_Total'");
            var frequency = p?.Int("ProcessorFrequency") ?? 0;
            var performance = p?.Int("PercentProcessorPerformance") ?? 0;
            if (frequency > 0 && performance > 0)
            {
                var mhz = (int)Math.Round(frequency * performance / 100.0);
                if (best is null || mhz > best) best = mhz;
            }
            Thread.Sleep(150);
        }
        return best;
    }

    public static IReadOnlyList<BiosSettingsSnapshot> Load(string? file = null)
    {
        file ??= StoreFile;
        try { return File.Exists(file) ? Json.Deserialize<List<BiosSettingsSnapshot>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception ex)
        {
            Log.Warn($"BIOS ayar kaydı okunamadı: {ex.Message}");
            return [];
        }
    }

    public static void Save(BiosSettingsSnapshot snapshot, string? file = null)
    {
        file ??= StoreFile;
        var list = Load(file).Prepend(snapshot).OrderByDescending(s => s.Time).Take(MaxSnapshots).ToList();
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, Json.Serialize(list));
        File.Move(tmp, file, overwrite: true);
        Log.Info($"BIOS ayarları kaydedildi ({snapshot.Reason}): RAM {snapshot.RamSpeedMts}, CPU {snapshot.CpuMhz}, SecureBoot {snapshot.SecureBoot}");
    }

    public static BiosSettingsSnapshot CaptureAndSave(SystemInfo? system, string reason, string? file = null)
    {
        var s = Capture(system, reason);
        Save(s, file);
        return s;
    }

    /// <summary>The latest snapshot taken under a different BIOS version than the current one (i.e. before an update).</summary>
    public static BiosSettingsSnapshot? BeforeUpdate(IReadOnlyList<BiosSettingsSnapshot> snapshots, string? currentBiosVersion)
    {
        if (currentBiosVersion is null || snapshots.Count == 0) return null;
        var latest = snapshots.OrderByDescending(s => s.Time).First();
        // A snapshot taken on the current BIOS is the new baseline: nothing to compare any more.
        return latest.BiosVersion is not null && !latest.BiosVersion.Equals(currentBiosVersion, StringComparison.OrdinalIgnoreCase) ? latest : null;
    }

    /// <summary>Settings that were in effect before and are not any more.</summary>
    public static IReadOnlyList<BiosSettingChange> Compare(BiosSettingsSnapshot before, BiosSettingsSnapshot after)
    {
        var changes = new List<BiosSettingChange>();
        static string OnOff(bool v) => v ? "Açık" : "Kapalı";

        if (before.RamSpeedMts is { } r0 && after.RamSpeedMts is { } r1 && r1 < r0 - 50)
            changes.Add(new("RAM hızı", $"{r0} MT/s", $"{r1} MT/s",
                $"BIOS'ta XMP/EXPO profilini açın ya da DRAM Frequency'yi {r0} yapın (önceki DRAM voltajını ve gecikmelerini de girin).", true));
        if (before.SecureBoot == true && after.SecureBoot == false)
            changes.Add(new("Güvenli Önyükleme (Secure Boot)", OnOff(true), OnOff(false),
                "BIOS'ta Secure Boot'u açın (MSI: Settings → Advanced → Windows OS Configuration). Valorant (Vanguard) gibi hile korumalı oyunlar ister.", true));
        if (before.Tpm == true && after.Tpm == false)
            changes.Add(new("TPM", OnOff(true), OnOff(false),
                "BIOS'ta fTPM (AMD) / PTT (Intel) seçeneğini açın. Windows 11, BitLocker ve Valorant gerektirir.", true));
        if (before.Virtualization == true && after.Virtualization == false)
            changes.Add(new("Sanallaştırma", OnOff(true), OnOff(false),
                "BIOS'ta SVM Mode (AMD) / Intel Virtualization Technology'yi açın. WSL, Docker, Android emülatörleri ister.", false));
        if (before.CpuMhz is { } c0 && after.CpuMhz is { } c1 && c1 < c0 * 0.95)
            changes.Add(new("İşlemci hızı (ölçülen)", $"~{c0} MHz", $"~{c1} MHz",
                "Daha önce işlemciyi hızlandırdıysanız BIOS'ta CPU Ratio ve CPU Core Voltage ayarlarını yeniden yapın.", false));
        return changes;
    }

    /// <summary>One-line summary of a snapshot for UI/CLI.</summary>
    public static string Describe(BiosSettingsSnapshot s)
    {
        static string B(bool? v) => v switch { true => "açık", false => "kapalı", null => "?" };
        return $"RAM {(s.RamSpeedMts is { } r ? $"{r} MT/s" : "?")} · işlemci {(s.CpuMhz is { } c ? $"~{c} MHz" : "?")} · " +
               $"Secure Boot {B(s.SecureBoot)} · TPM {B(s.Tpm)} · sanallaştırma {B(s.Virtualization)}";
    }
}
