namespace DriverPilot.Core.Cleanup;

public enum CleanupRisk
{
    /// <summary>Always safe to delete (temp files, caches that rebuild themselves).</summary>
    Safe,
    /// <summary>Safe, but the user may notice (e.g. recycle bin emptied, logs gone).</summary>
    Moderate,
    /// <summary>For advanced users / IT; off by default.</summary>
    Advanced,
}

public sealed record CleanupAnalysis(string TargetId, long Bytes, int Items, string? Note = null);

public sealed record CleanupResult(string TargetId, long BytesFreed, int ItemsDeleted, int ItemsSkipped, bool DryRun, string? Message = null);

public interface ICleanupTarget
{
    string Id { get; }
    string Name { get; }
    string Description { get; }
    CleanupRisk Risk { get; }
    bool RequiresAdmin { get; }
    /// <summary>Selected by the one-click "Hızlı temizlik" button.</summary>
    bool DefaultSelected { get; }

    Task<CleanupAnalysis> AnalyzeAsync(CancellationToken ct);
    Task<CleanupResult> CleanAsync(bool dryRun, CancellationToken ct);
}
