using System.Text.Json.Serialization;

namespace DriverPilot.Core.Models;

public enum UpdateCategory { Driver, Bios, Firmware, Application, Utility, Other }

public enum UpdateSeverity { Optional, Recommended, Critical }

public enum InstallKind
{
    /// <summary>Installed through the Windows Update Agent API.</summary>
    WindowsUpdate,
    /// <summary>A package containing INF files, installed with pnputil.</summary>
    InfPackage,
    /// <summary>A vendor installer (EXE/MSI) run with silent arguments.</summary>
    Executable,
    /// <summary>Delegated to the OEM's own tool (dcu-cli, HPIA, Thin Installer).</summary>
    OemTool,
    /// <summary>Cannot be installed automatically; the user is pointed to the vendor page.</summary>
    ManualLink,
}

/// <summary>A newer driver/BIOS/firmware candidate found by a provider.</summary>
public sealed class DriverUpdate
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    /// <summary>Name of the provider that found it (e.g. "Windows Update", "Lenovo").</summary>
    public string Source { get; init; } = "";
    public UpdateCategory Category { get; init; } = UpdateCategory.Driver;
    public UpdateSeverity Severity { get; init; } = UpdateSeverity.Recommended;
    public InstallKind InstallKind { get; init; }

    public string? DeviceName { get; init; }
    public string? DeviceInstanceId { get; init; }
    public string? HardwareId { get; init; }
    public string? DeviceClass { get; init; }
    public string? Manufacturer { get; init; }

    public string? CurrentVersion { get; init; }
    public DateTime? CurrentDate { get; init; }
    public string? NewVersion { get; init; }
    public DateTime? NewDate { get; init; }

    public string? DownloadUrl { get; init; }
    public long? SizeBytes { get; init; }
    public string? Sha256 { get; init; }
    public string? Md5 { get; init; }
    public string? SilentArguments { get; init; }
    public bool RebootRequired { get; init; }
    public string? InfoUrl { get; init; }
    public string? Description { get; init; }

    /// <summary>Provider-specific object (e.g. the WUA IUpdate COM object). Not serialized.</summary>
    [JsonIgnore] public object? Payload { get; set; }

    [JsonIgnore] public bool IsBiosOrFirmware => Category is UpdateCategory.Bios or UpdateCategory.Firmware;

    public override string ToString() => $"[{Source}] {Title} {CurrentVersion} -> {NewVersion}";
}
