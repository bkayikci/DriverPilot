using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Tuning;

public enum StartupLocation { UserRun, MachineRun, MachineRun32, UserStartupFolder, CommonStartupFolder }

public sealed class StartupItem
{
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public StartupLocation Location { get; init; }
    public bool Enabled { get; set; }
    public bool RequiresAdmin => Location is StartupLocation.MachineRun or StartupLocation.MachineRun32 or StartupLocation.CommonStartupFolder;
    public string LocationText => Location switch
    {
        StartupLocation.UserRun => "Kullanıcı (Run)",
        StartupLocation.MachineRun => "Tüm kullanıcılar (Run)",
        StartupLocation.MachineRun32 => "Tüm kullanıcılar (Run32)",
        StartupLocation.UserStartupFolder => "Başlangıç klasörü",
        StartupLocation.CommonStartupFolder => "Ortak başlangıç klasörü",
        _ => Location.ToString(),
    };
    /// <summary>Executable path extracted from the command line, for display and publisher lookup.</summary>
    public string? ExecutablePath => StartupManager.ExtractExecutable(Command);
}

/// <summary>
/// Lists and toggles startup programs exactly like Task Manager does: by writing the StartupApproved
/// registry flags. Nothing is deleted, so every change is reversible.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupItem> List()
    {
        var items = new List<StartupItem>();
        ReadRun(items, Registry.CurrentUser, RunKey, StartupLocation.UserRun);
        ReadRun(items, Registry.LocalMachine, RunKey, StartupLocation.MachineRun);
        ReadRun(items, Registry.LocalMachine, Run32Key, StartupLocation.MachineRun32);
        ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupLocation.UserStartupFolder);
        ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupLocation.CommonStartupFolder);
        return items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static void SetEnabled(StartupItem item, bool enabled)
    {
        if (item.RequiresAdmin) Elevation.Require("Tüm kullanıcılar için başlangıç ayarı");
        var (hive, sub) = ApprovedKey(item.Location);
        using var key = hive.CreateSubKey(ApprovedBase + sub, true);
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
            BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
        key.SetValue(item.Name, data, RegistryValueKind.Binary);
        item.Enabled = enabled;
        Log.Info($"Başlangıç öğesi {(enabled ? "etkinleştirildi" : "devre dışı bırakıldı")}: {item.Name}");
    }

    private static void ReadRun(List<StartupItem> items, RegistryKey hive, string path, StartupLocation loc)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = key.GetValue(name)?.ToString() ?? "";
                items.Add(new StartupItem { Name = name, Command = cmd, Location = loc, Enabled = IsApproved(loc, name) });
            }
        }
        catch (Exception ex) { Log.Debug($"Run okunamadı {path}: {ex.Message}"); }
    }

    private static void ReadFolder(List<StartupItem> items, string folder, StartupLocation loc)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                items.Add(new StartupItem { Name = name, Command = f, Location = loc, Enabled = IsApproved(loc, name) });
            }
        }
        catch (Exception ex) { Log.Debug($"Başlangıç klasörü okunamadı {folder}: {ex.Message}"); }
    }

    private static bool IsApproved(StartupLocation loc, string name)
    {
        var (hive, sub) = ApprovedKey(loc);
        try
        {
            using var key = hive.OpenSubKey(ApprovedBase + sub);
            if (key?.GetValue(name) is byte[] { Length: > 0 } data)
                return IsEnabledFlag(data[0]);
        }
        catch { /* treat as enabled */ }
        return true;
    }

    /// <summary>Even first byte (0x02, 0x06) = enabled; odd (0x03, 0x07) = disabled.</summary>
    internal static bool IsEnabledFlag(byte b) => (b & 0x1) == 0;

    private static (RegistryKey Hive, string Sub) ApprovedKey(StartupLocation loc) => loc switch
    {
        StartupLocation.UserRun => (Registry.CurrentUser, "Run"),
        StartupLocation.MachineRun => (Registry.LocalMachine, "Run"),
        StartupLocation.MachineRun32 => (Registry.LocalMachine, "Run32"),
        StartupLocation.UserStartupFolder => (Registry.CurrentUser, "StartupFolder"),
        StartupLocation.CommonStartupFolder => (Registry.LocalMachine, "StartupFolder"),
        _ => throw new ArgumentOutOfRangeException(nameof(loc)),
    };

    internal static string? ExtractExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }
}
