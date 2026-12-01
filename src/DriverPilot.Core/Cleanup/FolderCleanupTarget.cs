using DriverPilot.Core.Util;

namespace DriverPilot.Core.Cleanup;

/// <summary>
/// Deletes files inside one or more folders. Files in use are skipped, recently modified files can be
/// protected with <see cref="MinimumAge"/>, and the folders themselves are kept.
/// </summary>
public class FolderCleanupTarget : ICleanupTarget
{
    private readonly Func<IEnumerable<string>> _folders;

    public FolderCleanupTarget(string id, string name, string description, Func<IEnumerable<string>> folders)
    {
        Id = id;
        Name = name;
        Description = description;
        _folders = folders;
    }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public CleanupRisk Risk { get; init; } = CleanupRisk.Safe;
    public bool RequiresAdmin { get; init; }
    public bool DefaultSelected { get; init; } = true;
    /// <summary>Files newer than this are left alone (protects files of running installers/apps).</summary>
    public TimeSpan MinimumAge { get; init; } = TimeSpan.Zero;
    /// <summary>Optional file name patterns (e.g. "*.dmp"); default is all files.</summary>
    public string[] Patterns { get; init; } = ["*"];
    /// <summary>Whether to search subfolders.</summary>
    public bool Recursive { get; init; } = true;
    /// <summary>Also remove the emptied sub-directories.</summary>
    public bool RemoveEmptyDirectories { get; init; } = true;
    /// <summary>Windows services to stop before cleaning and restart afterwards (requires admin).</summary>
    public string[] StopServices { get; init; } = [];

    public IEnumerable<string> Folders => _folders()
        .Where(f => !string.IsNullOrWhiteSpace(f))
        .Select(Environment.ExpandEnvironmentVariables)
        .Where(SafePath.IsAllowedRoot)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(Directory.Exists);

    public Task<CleanupAnalysis> AnalyzeAsync(CancellationToken ct) => Task.Run(() =>
    {
        long bytes = 0;
        var items = 0;
        foreach (var file in EnumerateCandidates(ct))
        {
            try { bytes += new FileInfo(file).Length; items++; }
            catch { /* vanished or no access */ }
        }
        return new CleanupAnalysis(Id, bytes, items);
    }, ct);

    public async Task<CleanupResult> CleanAsync(bool dryRun, CancellationToken ct)
    {
        if (RequiresAdmin && !dryRun && !Elevation.IsAdministrator)
            return new CleanupResult(Id, 0, 0, 0, dryRun, "Yönetici yetkisi gerekiyor.");

        var stopped = new List<string>();
        if (!dryRun)
        {
            foreach (var svc in StopServices)
            {
                var r = await ProcessRunner.RunAsync(ProcessRunner.SystemTool("net.exe"), $"stop {svc} /y", TimeSpan.FromMinutes(2), ct);
                if (r.ExitCode == 0) stopped.Add(svc);
            }
        }

        try
        {
            return await Task.Run(() => DeleteFiles(dryRun, ct), ct);
        }
        finally
        {
            foreach (var svc in stopped)
                await ProcessRunner.RunAsync(ProcessRunner.SystemTool("net.exe"), $"start {svc}", TimeSpan.FromMinutes(2), CancellationToken.None);
        }
    }

    private CleanupResult DeleteFiles(bool dryRun, CancellationToken ct)
    {
        long freed = 0;
        int deleted = 0, skipped = 0;
        foreach (var file in EnumerateCandidates(ct).ToList())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(file);
                var len = fi.Length;
                if (!dryRun)
                {
                    if (fi.IsReadOnly) fi.IsReadOnly = false;
                    fi.Delete();
                }
                freed += len;
                deleted++;
            }
            catch
            {
                skipped++; // locked by a running process — expected for temp folders
            }
        }

        if (!dryRun && RemoveEmptyDirectories && Recursive)
        {
            foreach (var root in Folders)
                RemoveEmptySubdirectories(root, MinimumAge > TimeSpan.Zero ? DateTime.Now - MinimumAge : DateTime.MaxValue);
        }

        return new CleanupResult(Id, freed, deleted, skipped, dryRun,
            skipped > 0 ? $"{skipped} dosya kullanımda olduğu için atlandı." : null);
    }

    protected virtual IEnumerable<string> EnumerateCandidates(CancellationToken ct)
    {
        var cutoff = DateTime.Now - MinimumAge;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = Recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };
        foreach (var root in Folders)
        {
            foreach (var pattern in Patterns)
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(root, pattern, options); }
                catch { continue; }
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (MinimumAge > TimeSpan.Zero)
                    {
                        DateTime lastWrite;
                        try { lastWrite = File.GetLastWriteTime(f); } catch { continue; }
                        if (lastWrite > cutoff) continue;
                    }
                    yield return f;
                }
            }
        }
    }

    /// <param name="cutoff">Only folders not modified since this time are removed (protects folders a running installer just created).</param>
    private static void RemoveEmptySubdirectories(string root, DateTime cutoff)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         IgnoreInaccessible = true,
                         AttributesToSkip = FileAttributes.ReparsePoint,
                     }).OrderByDescending(d => d.Length))
            {
                try
                {
                    if (Directory.GetLastWriteTime(dir) < cutoff && Directory.GetCreationTime(dir) < cutoff && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch { /* in use */ }
            }
        }
        catch { /* ignore */ }
    }
}

/// <summary>Guards against ever cleaning a dangerous root (C:\, Windows, Program Files, the user profile itself...).</summary>
public static class SafePath
{
    public static bool IsAllowedRoot(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return false; }

        var forbidden = new[]
        {
            Path.GetPathRoot(full)?.TrimEnd('\\'),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        };
        if (forbidden.Any(f => !string.IsNullOrEmpty(f) && string.Equals(f.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase)))
            return false;
        // Needs at least two levels below the drive root (e.g. C:\X\Y) unless it's a known leftover folder.
        var depth = full.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth >= 3) return true;
        if (depth == 2 && KnownLeftoverRoots.Contains(Path.GetFileName(full))) return true;
        return depth >= 2 && !IsDirectlyUnderDriveRoot(full);
    }

    /// <summary>Driver extraction folders vendors leave on the system drive root.</summary>
    public static readonly HashSet<string> KnownLeftoverRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "SWSetup", "DRIVERS", "AMD", "NVIDIA", "Intel",
    };

    private static bool IsDirectlyUnderDriveRoot(string full) =>
        string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\'), Path.GetPathRoot(full)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
