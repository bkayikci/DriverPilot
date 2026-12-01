using System.Security.AccessControl;
using System.Security.Principal;

namespace DriverPilot.Core.Util;

/// <summary>
/// Protects the machine-wide data folder (C:\ProgramData\DriverPilot) used by elevated runs and the SYSTEM task.
/// ProgramData lets every user create files in new subfolders, which would let a standard user plant catalogs,
/// installers or DLLs that DriverPilot later runs as administrator. We therefore:
///  1. replace the folder's ACL with SYSTEM/Administrators = full control, Users = read only (no inheritance from ProgramData);
///  2. delete anything inside that is not owned by SYSTEM, Administrators or TrustedInstaller (i.e. planted beforehand).
/// </summary>
public static class SecureStore
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Secured = new(StringComparer.OrdinalIgnoreCase);

    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    public static void EnsureSecured(string root)
    {
        if (!Elevation.IsAdministrator) return;
        lock (Gate)
        {
            if (!Secured.Add(root)) return;
            try
            {
                // 1. The root itself must be a real folder owned by a trusted account. A standard user could
                //    pre-create it as a junction (redirecting our ACL change and purge elsewhere) or own it.
                var existing = new DirectoryInfo(root);
                if (existing.Exists && existing.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    Log.Warn($"Veri klasörü bir bağlantı noktası (junction/symlink) idi, kaldırıldı: {root}");
                    Directory.Delete(root); // removes only the link, never the target
                }
                else if (existing.Exists && !IsTrustedOwner(OwnerOf(existing)))
                {
                    MoveAside(root, "güvenilmeyen sahip");
                }

                var dir = Directory.CreateDirectory(root);
                dir.SetAccessControl(BuildAcl());

                // 2. Remove anything planted inside. If something cannot be removed (deny-ACL, open handle),
                //    don't brick elevated mode: move the whole folder aside and start from a clean, secured one.
                int removed;
                try { removed = PurgeForeignEntries(dir); }
                catch (IOException ex)
                {
                    Log.Warn($"Güvenilmeyen öğe temizlenemedi ({ex.Message}); veri klasörü yenileniyor.");
                    MoveAside(root, "temizlenemeyen öğe");
                    dir = Directory.CreateDirectory(root);
                    dir.SetAccessControl(BuildAcl());
                    removed = 0;
                }
                if (removed > 0) Log.Warn($"Güvenli veri klasöründe yönetici dışı kullanıcıya ait {removed} öğe bulundu ve silindi: {root}");
            }
            catch (Exception ex)
            {
                // Never run elevated work from an unprotected folder.
                Secured.Remove(root);
                throw new UnauthorizedAccessException($"Veri klasörü güvenli hale getirilemedi ({root}): {ex.Message}", ex);
            }
        }
    }

    internal static DirectorySecurity BuildAcl()
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.SetOwner(Admins);
        return sec;
    }

    /// <summary>
    /// SYSTEM, Administrators and TrustedInstaller always; plus the current user's own SID while elevated
    /// (with UAC off, or "object creator" as default owner, files an admin creates are owned by the user SID —
    /// deleting those would wipe backups, history and the IT policy on every run).
    /// </summary>
    public static bool IsTrustedOwner(SecurityIdentifier? owner)
    {
        if (owner is null) return false;
        if (owner.Equals(System) || owner.Equals(Admins) || owner.Equals(TrustedInstaller)) return true;
        if (!Elevation.IsAdministrator) return false;
        using var me = WindowsIdentity.GetCurrent();
        return me.User is { } user && owner.Equals(user);
    }

    private static SecurityIdentifier? OwnerOf(FileSystemInfo entry)
    {
        try
        {
            return entry switch
            {
                DirectoryInfo d => d.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier,
                FileInfo f => f.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier,
                _ => null,
            };
        }
        catch { return null; } // unreadable → treat as foreign
    }

    /// <summary>Renames an untrusted folder out of the way (nothing reads from it afterwards).</summary>
    private static void MoveAside(string root, string reason)
    {
        var aside = $"{root.TrimEnd('\\')}.guvenilmeyen-{DateTime.Now:yyyyMMddHHmmss}";
        Directory.Move(root, aside);
        Log.Warn($"Veri klasörü kenara alındı ({reason}): {aside}");
    }

    internal static int PurgeForeignEntries(DirectoryInfo root)
    {
        var removed = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 };
        foreach (var entry in root.EnumerateFileSystemInfos("*", options))
        {
            var owner = OwnerOf(entry);

            if (!IsTrustedOwner(owner) || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                try
                {
                    if (entry is DirectoryInfo d && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) d.Delete(recursive: true);
                    else entry.Delete();
                    removed++;
                }
                catch (Exception ex)
                {
                    throw new IOException($"Güvenilmeyen öğe silinemedi: {entry.FullName}", ex);
                }
                continue;
            }
            if (entry is DirectoryInfo sub) removed += PurgeForeignEntries(sub);
        }
        return removed;
    }
}
