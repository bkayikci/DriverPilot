using System.Globalization;
using System.Management;

namespace DriverPilot.Core.Util;

/// <summary>Small helpers around System.Management that never throw on missing properties.</summary>
public static class Wmi
{
    public static List<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2")
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql));
            searcher.Options.ReturnImmediately = true;
            foreach (var o in searcher.Get()) list.Add(o);
        }
        catch (Exception ex)
        {
            Log.Debug($"WMI query failed ({scope}: {wql}): {ex.Message}");
        }
        return list;
    }

    public static ManagementBaseObject? First(string wql, string scope = @"root\cimv2") =>
        Query(wql, scope).FirstOrDefault();

    public static object? Get(this ManagementBaseObject o, string name)
    {
        try { return o[name]; }
        catch (ManagementException) { return null; }
    }

    public static string? Str(this ManagementBaseObject o, string name)
    {
        var v = o.Get(name)?.ToString()?.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }

    public static string[] StrArray(this ManagementBaseObject o, string name) =>
        o.Get(name) is string[] arr ? arr : [];

    public static int Int(this ManagementBaseObject o, string name, int fallback = 0) =>
        o.Get(name) is { } v && int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out var i) ? i : fallback;

    public static ulong ULong(this ManagementBaseObject o, string name) =>
        o.Get(name) is { } v && ulong.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out var i) ? i : 0;

    public static bool? Bool(this ManagementBaseObject o, string name) => o.Get(name) as bool?;

    public static DateTime? Date(this ManagementBaseObject o, string name)
    {
        var s = o.Str(name);
        if (s is null) return null;
        try { return ManagementDateTimeConverter.ToDateTime(s); }
        catch { return null; }
    }

    public static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");
}
