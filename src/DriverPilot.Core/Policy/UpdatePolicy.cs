using System.Text.RegularExpressions;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Policy;

/// <summary>
/// IT policy controlling what may be installed. Loaded from policy.json (ProgramData\DriverPilot) or a --policy file.
/// </summary>
public sealed class UpdatePolicy
{
    public static UpdatePolicy Default => new();

    public bool AllowBios { get; set; }
    public bool AllowFirmware { get; set; } = true;
    public bool AllowOptional { get; set; } = true;
    public bool CreateRestorePoint { get; set; } = true;
    public bool BackupDrivers { get; set; } = true;
    /// <summary>Provider names to skip, e.g. ["Windows Update"].</summary>
    public List<string> DisabledProviders { get; set; } = [];
    /// <summary>Hardware IDs (exact, case-insensitive) that must never be updated.</summary>
    public List<string> ExcludedHardwareIds { get; set; } = [];
    /// <summary>Regex patterns matched against update titles.</summary>
    public List<string> ExcludedTitlePatterns { get; set; } = [];
    /// <summary>Do not offer updates released less than N days ago (lets IT wait for regressions to surface).</summary>
    public int MinimumReleaseAgeDays { get; set; }

    public bool IsAllowed(DriverUpdate u, out string reason)
    {
        reason = "";
        // AllowBios gates *installing* BIOS. Notification-only entries (ManualLink) install nothing, so they stay visible;
        // IT can still hide them with DisabledProviders ["Anakart"] or a title pattern.
        if (u.Category == UpdateCategory.Bios && !AllowBios && u.InstallKind != InstallKind.ManualLink)
        { reason = "BIOS güncellemeleri politika ile kapalı"; return false; }
        if (u.Category == UpdateCategory.Firmware && !AllowFirmware) { reason = "Firmware güncellemeleri politika ile kapalı"; return false; }
        if (u.Severity == UpdateSeverity.Optional && !AllowOptional) { reason = "İsteğe bağlı güncellemeler kapalı"; return false; }
        if (DisabledProviders.Contains(u.Source, StringComparer.OrdinalIgnoreCase)) { reason = $"{u.Source} kaynağı kapalı"; return false; }
        if (u.HardwareId is not null && ExcludedHardwareIds.Contains(u.HardwareId, StringComparer.OrdinalIgnoreCase))
        { reason = "Donanım kimliği hariç tutulmuş"; return false; }
        foreach (var p in ExcludedTitlePatterns)
        {
            if (Regex.IsMatch(u.Title, p, RegexOptions.IgnoreCase)) { reason = $"Başlık filtresi: {p}"; return false; }
        }
        if (MinimumReleaseAgeDays > 0 && u.NewDate is { } d && (DateTime.Now - d).TotalDays < MinimumReleaseAgeDays)
        { reason = $"{MinimumReleaseAgeDays} günden yeni sürüm"; return false; }
        return true;
    }

    private static readonly System.Text.Json.JsonSerializerOptions ReadOptions = new(Json.Options)
    {
        ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Loads the policy. Fails closed: an explicitly requested file must exist and be valid, and an existing
    /// policy.json that cannot be parsed is an error rather than a silent fallback to permissive defaults
    /// (which would drop IT's exclusions).
    /// </summary>
    public static UpdatePolicy Load(string? path = null)
    {
        if (path is not null)
        {
            if (!File.Exists(path)) throw new ArgumentException($"Politika dosyası bulunamadı: {path}");
            return Parse(path);
        }
        var existing = AppPaths.PolicyCandidates.FirstOrDefault(File.Exists);
        return existing is null ? Default : Parse(existing);
    }

    private static UpdatePolicy Parse(string path)
    {
        UpdatePolicy? policy;
        try
        {
            policy = System.Text.Json.JsonSerializer.Deserialize<UpdatePolicy>(File.ReadAllText(path), ReadOptions);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Politika dosyası geçersiz ({path}): {ex.Message}", ex);
        }
        policy ??= Default;
        foreach (var pattern in policy.ExcludedTitlePatterns)
        {
            try { _ = new Regex(pattern); }
            catch (ArgumentException ex) { throw new InvalidDataException($"Politikadaki başlık filtresi geçersiz: '{pattern}' ({ex.Message})", ex); }
        }
        Log.Info($"Politika yüklendi: {path}");
        return policy;
    }

    /// <summary>True when an update targets an excluded device: checks every hardware/compatible ID of the device.</summary>
    public bool IsDeviceExcluded(IEnumerable<string> deviceIds) =>
        ExcludedHardwareIds.Count > 0 &&
        deviceIds.Any(id => ExcludedHardwareIds.Any(x =>
            id.Equals(x, StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(x + "&", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase)));

    public void Save(string? path = null) => File.WriteAllText(path ?? AppPaths.PolicyFile, Json.Serialize(this));
}
