using DriverPilot.Core.Models;
using DriverPilot.Core.Policy;

namespace DriverPilot.Core.Providers;

/// <summary>Everything a provider may need to decide which updates apply.</summary>
public sealed class ScanContext
{
    public required SystemInfo System { get; init; }
    public required IReadOnlyList<DeviceInfo> Devices { get; init; }
    public UpdatePolicy Policy { get; init; } = UpdatePolicy.Default;
    public HttpClient Http { get; init; } = Net.SharedHttp;

    public DeviceInfo? FindDevice(string hardwareId) => Devices.FirstOrDefault(d => d.MatchesHardwareId(hardwareId));
}

public sealed class InstallContext
{
    public required ScanContext Scan { get; init; }
    public bool DryRun { get; init; }
    public IProgress<string>? Progress { get; init; }
    /// <summary>Directory the provider may use for downloads/extraction for this update.</summary>
    public required string WorkDirectory { get; init; }
}

public sealed record ProviderInstallResult(bool Success, bool RebootRequired, string Message, int? ExitCode = null);

public interface IDriverProvider
{
    /// <summary>Display name, shown as the "source" of an update.</summary>
    string Name { get; }

    /// <summary>Whether the provider is relevant for this machine (e.g. Lenovo provider only on Lenovo).</summary>
    bool IsApplicable(SystemInfo system);

    Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct);

    Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct);
}

public static class Net
{
    public static readonly HttpClient SharedHttp = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) DriverPilot/0.1");
        return http;
    }
}
