using System.Globalization;
using System.Text.RegularExpressions;
using DriverPilot.Core.Models;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>Hardware-ID and version helpers shared by the OEM providers.</summary>
public static partial class OemMatching
{
    /// <summary>PowerShell "-like" semantics: whole-string, case-insensitive, '*' and '?' wildcards.</summary>
    public static bool Like(string? input, string pattern)
    {
        if (input is null) return false;
        if (pattern.IndexOfAny(['*', '?']) < 0)
            return string.Equals(input, pattern, StringComparison.OrdinalIgnoreCase);
        var regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        return Regex.IsMatch(input, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    /// <summary>True when <paramref name="input"/> contains <paramref name="pattern"/> (which may itself contain wildcards).</summary>
    public static bool ContainsLike(string? input, string pattern)
    {
        if (input is null) return false;
        if (pattern.IndexOfAny(['*', '?']) < 0)
            return input.Contains(pattern, StringComparison.OrdinalIgnoreCase);
        return Like(input, "*" + pattern + "*");
    }

    public static bool HasHardwareId(DeviceInfo device, string id) =>
        device.HardwareIds.Any(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase));

    public readonly record struct PciId(string Vendor, string Device, string? SubSystem);

    [GeneratedRegex(@"^PCI\\VEN_(?<ven>[0-9A-F]{4})&DEV_(?<dev>[0-9A-F]{4})(?:&SUBSYS_(?<sub>[0-9A-F]{8}))?", RegexOptions.IgnoreCase)]
    private static partial Regex PciRegex();

    [GeneratedRegex(@"\\VID_(?<vid>[0-9A-F]{4})&PID_(?<pid>[0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex UsbRegex();

    public static IEnumerable<PciId> PciIds(DeviceInfo device)
    {
        foreach (var h in device.HardwareIds)
        {
            var m = PciRegex().Match(h);
            if (m.Success)
                yield return new PciId(m.Groups["ven"].Value.ToUpperInvariant(), m.Groups["dev"].Value.ToUpperInvariant(),
                    m.Groups["sub"].Success ? m.Groups["sub"].Value.ToUpperInvariant() : null);
        }
    }

    public static IEnumerable<(string Vid, string Pid)> UsbIds(DeviceInfo device)
    {
        foreach (var h in device.HardwareIds)
        {
            var m = UsbRegex().Match(h);
            if (m.Success) yield return (m.Groups["vid"].Value.ToUpperInvariant(), m.Groups["pid"].Value.ToUpperInvariant());
        }
    }

    [GeneratedRegex(@"^\d+(\.\d+){3}$")]
    private static partial Regex FourPartRegex();

    /// <summary>True for INF-style a.b.c.d versions, the only kind we compare against installed driver versions.</summary>
    public static bool IsFourPartVersion(string? v) => v is not null && FourPartRegex().IsMatch(v.Trim());

    /// <summary>
    /// Version-first comparison used for OEM catalogs: when both versions are present the version decides
    /// (OEM catalogs list the INF version of the packaged driver); otherwise fall back to the driver date.
    /// </summary>
    public static bool IsNewerDriver(string? candidateVersion, DateTime? candidateDate, string? installedVersion, DateTime? installedDate)
    {
        var cand = DriverVersion.Parse(candidateVersion);
        var inst = DriverVersion.Parse(installedVersion);
        if (!cand.IsEmpty && !inst.IsEmpty) return cand > inst;
        if (candidateDate is { } cd && NormalizeDriverDate(installedDate) is { } id) return cd.Date > id;
        return false;
    }

    /// <summary>
    /// Driver dates are midnight UTC values; WMI hands them back converted to local time, which can shift the day
    /// in negative UTC offsets (LSUClient issue #33). Returns the calendar date in UTC.
    /// </summary>
    public static DateTime? NormalizeDriverDate(DateTime? date) =>
        date is not { } d ? null : (d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d).Date;

    /// <summary>Parses dates in the handful of formats OEM catalogs use.</summary>
    public static DateTime? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string[] formats =
        [
            "yyyy-MM-dd", "MM/dd/yyyy", "M/d/yyyy", "MMMM d, yyyy", "MMMM dd, yyyy", "MMMM d,yyyy", "MMMM dd,yyyy", "yyyyMMdd",
        ];
        var t = text.Trim();
        if (DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) return d.Date;
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) return dto.Date;
        return null;
    }
}
