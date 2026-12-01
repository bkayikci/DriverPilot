namespace DriverPilot.Core.Models;

/// <summary>A third-party driver package staged in the Windows DriverStore (oemNN.inf).</summary>
public sealed class DriverPackage
{
    public string PublishedName { get; init; } = "";
    public string OriginalName { get; init; } = "";
    public string Provider { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string ClassGuid { get; init; } = "";
    public DriverVersion Version { get; init; }
    public DateTime? Date { get; init; }
    public string? Signer { get; init; }
    public IReadOnlyList<PackageDevice> Devices { get; init; } = [];

    public bool InUse => Devices.Count > 0;

    public override string ToString() => $"{PublishedName} ({OriginalName} {Version} {Date:yyyy-MM-dd})";
}

public sealed record PackageDevice(string InstanceId, string? Description, string? Status);
