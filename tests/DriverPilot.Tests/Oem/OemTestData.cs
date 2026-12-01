using DriverPilot.Core.Models;
using DriverPilot.Core.Providers;

namespace DriverPilot.Tests.Oem;

internal static class OemTestData
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Oem", "Fixtures", name);

    public static string ReadFixture(string name) => File.ReadAllText(FixturePath(name));

    public static SystemInfo Sys(OemVendor vendor, string? platformId, string? bios = null, int build = 26200,
        string? displayVersion = "25H2", string? sku = null) => new()
    {
        Manufacturer = vendor.ToString(),
        Model = platformId ?? "",
        Vendor = vendor,
        PlatformId = platformId,
        SystemSku = sku ?? platformId,
        BiosVersion = bios,
        OsBuild = build,
        OsVersion = $"10.0.{build}",
        OsArchitecture = "64 bit",
        OsDisplayVersion = displayVersion,
    };

    public static DeviceInfo Device(string name, string[] hardwareIds, string? version = null, DateTime? date = null, int problem = 0) => new()
    {
        InstanceId = hardwareIds[0] + "\\1&TEST&0",
        Name = name,
        ClassName = "System",
        HardwareIds = hardwareIds,
        DriverVersion = version,
        DriverDate = date,
        ProblemCode = problem,
        DriverInf = version is null ? null : "oem42.inf",
    };

    public static InstallContext DryRunContext(SystemInfo system) => new()
    {
        Scan = new ScanContext { System = system, Devices = [] },
        DryRun = true,
        WorkDirectory = Path.Combine(Path.GetTempPath(), "DriverPilot.Tests", "work"),
    };
}
