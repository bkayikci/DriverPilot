using DriverPilot.Core.History;
using DriverPilot.Core.Policy;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Scanning;
using DriverPilot.Core.Util;

namespace DriverPilot.App.ViewModels;

/// <summary>State shared by all pages (one instance per app run).</summary>
public sealed class AppState
{
    public static AppState Current { get; } = new();

    private Task<ScanContext>? _context;

    public UpdatePolicy Policy { get; private set; } = SafeLoadPolicy(out _policyError);
    private static string? _policyError;
    /// <summary>Set when policy.json exists but is invalid; the UI shows it and scanning stays blocked.</summary>
    public string? PolicyError => _policyError;

    private static UpdatePolicy SafeLoadPolicy(out string? error)
    {
        try { error = null; return UpdatePolicy.Load(); }
        catch (Exception ex) { error = ex.Message; Log.Error("Politika yüklenemedi", ex); return UpdatePolicy.Default; }
    }
    public List<IDriverProvider> Providers { get; } = ProviderRegistry.Default();
    public HistoryStore History { get; } = new();
    public ScanResult? LastScan { get; set; }
    public bool IsAdmin { get; } = Elevation.IsAdministrator;

    public event Action? ScanCompleted;

    /// <summary>Hardware inventory, collected once and reused by every page.</summary>
    public Task<ScanContext> GetContextAsync(bool refresh = false)
    {
        if (refresh || _context is null || _context.IsFaulted)
            _context = Task.Run(() => ScanService.CreateContext(Policy));
        return _context;
    }

    public void ReloadPolicy() => Policy = SafeLoadPolicy(out _policyError);

    public void RaiseScanCompleted() => ScanCompleted?.Invoke();
}
