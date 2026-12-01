using DriverPilot.Core.Util;

namespace DriverPilot.Core.History;

public enum HistoryKind { DriverInstall, DriverRollback, Cleanup, DriverStoreCleanup, Tweak, TweakRevert, StartupChange, Repair }

public sealed class HistoryEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public DateTime Time { get; init; } = DateTime.Now;
    public HistoryKind Kind { get; init; }
    public string Title { get; init; } = "";
    public bool Success { get; init; }
    public bool DryRun { get; init; }
    public string? Details { get; init; }
    /// <summary>Folder with exported driver packages that can be re-installed to roll back.</summary>
    public string? BackupPath { get; init; }
    public string? DeviceInstanceId { get; init; }
    public string? OldVersion { get; init; }
    /// <summary>Driver package (oemNN.inf) bound to the device right after the install.</summary>
    public string? InstalledInf { get; init; }
    /// <summary>Windows driver version on the device right after the install (comparable with WMI).</summary>
    public string? InstalledDriverVersion { get; init; }
    public string? NewVersion { get; init; }
    public long? BytesFreed { get; init; }
    public bool RebootRequired { get; init; }
    /// <summary>For a rollback entry: Id of the install entry it rolled back.</summary>
    public string? RollbackOf { get; init; }

    /// <summary>Set by <see cref="HistoryStore.Load"/> when a later successful rollback undid this install.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RolledBack { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string KindText => Kind switch
    {
        HistoryKind.DriverInstall => "Sürücü kurulumu",
        HistoryKind.DriverRollback => "Geri alma",
        HistoryKind.Cleanup => "Temizlik",
        HistoryKind.DriverStoreCleanup => "Eski sürücü temizliği",
        HistoryKind.Tweak => "Ayar uygulandı",
        HistoryKind.TweakRevert => "Ayar geri alındı",
        HistoryKind.StartupChange => "Başlangıç programı",
        HistoryKind.Repair => "Onarım",
        _ => Kind.ToString(),
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string ResultText => DryRun ? "Deneme" : Success ? (RolledBack ? "Başarılı (geri alındı)" : RebootRequired ? "Başarılı (yeniden başlatma)" : "Başarılı") : "Başarısız";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanRollback => Kind == HistoryKind.DriverInstall && Success && !DryRun && !RolledBack &&
                               BackupPath is not null && Directory.Exists(BackupPath);
}

/// <summary>Append-only JSON history of every change DriverPilot makes (shown in the UI and used for rollback).</summary>
public sealed class HistoryStore
{
    private static readonly object Gate = new();
    private readonly string _file;
    private readonly string[] _readFiles;

    /// <param name="file">Explicit file (tests); by default writes to the current data folder and reads both the
    /// machine and the user history so entries don't disappear when switching to/from elevated mode.</param>
    public HistoryStore(string? file = null)
    {
        _file = file ?? AppPaths.HistoryFile;
        _readFiles = file is null ? [.. AppPaths.HistoryCandidates.Append(_file).Distinct(StringComparer.OrdinalIgnoreCase)] : [file];
    }

    public IReadOnlyList<HistoryEntry> Load()
    {
        lock (Gate)
        {
            var entries = _readFiles.SelectMany(ReadFile)
                .GroupBy(e => e.Id).Select(g => g.First())
                .OrderByDescending(e => e.Time)
                .ToList();
            MarkRolledBack(entries);
            return entries;
        }
    }

    /// <summary>
    /// An install undone by a later successful rollback must not offer "Geri al" again. Rollback entries carry
    /// <see cref="HistoryEntry.RollbackOf"/>; older ones are matched by device, title and time.
    /// </summary>
    internal static void MarkRolledBack(IReadOnlyList<HistoryEntry> entries)
    {
        foreach (var rb in entries.Where(e => e.Kind == HistoryKind.DriverRollback && e.Success && !e.DryRun))
        {
            var install = rb.RollbackOf is not null
                ? entries.FirstOrDefault(e => e.Id == rb.RollbackOf)
                : entries.Where(e => e.Kind == HistoryKind.DriverInstall && e.Success && !e.DryRun && e.Time <= rb.Time &&
                                     string.Equals(e.DeviceInstanceId, rb.DeviceInstanceId, StringComparison.OrdinalIgnoreCase) &&
                                     rb.Title == $"Geri alma: {e.Title}")
                    .MaxBy(e => e.Time);
            if (install is not null) install.RolledBack = true;
        }
    }

    private static List<HistoryEntry> ReadFile(string file)
    {
        try
        {
            return File.Exists(file) ? Json.Deserialize<List<HistoryEntry>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception ex)
        {
            Log.Warn($"Geçmiş dosyası okunamadı ({file}): {ex.Message}");
            return [];
        }
    }

    public void Add(HistoryEntry entry)
    {
        lock (Gate)
        {
            var list = ReadFile(_file);
            list.Insert(0, entry);
            if (list.Count > 1000) list.RemoveRange(1000, list.Count - 1000);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(list));
            File.Move(tmp, _file, overwrite: true);
        }
    }
}
