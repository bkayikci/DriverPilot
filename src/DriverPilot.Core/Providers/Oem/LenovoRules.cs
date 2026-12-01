using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DriverPilot.Core.Models;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>Three-valued result of a Lenovo detection rule (Kleene logic).</summary>
public enum RuleResult { False, True, Unknown }

/// <summary>
/// Evaluates the &lt;Dependencies&gt; / &lt;DetectInstall&gt; trees of Lenovo package descriptors against the local machine.
/// Semantics follow LSUClient (Resolve-XMLDependencies / Test-MachineSatisfiesDependency). Rule types we cannot evaluate
/// (_ExternalDetection, _RegistryKey*, _EmbeddedControllerVersion, _Coreq, ...) yield <see cref="RuleResult.Unknown"/>,
/// and callers treat Unknown conservatively (package not applicable / assumed installed).
/// </summary>
public sealed class LenovoRuleEvaluator
{
    private readonly SystemInfo _system;
    private readonly IReadOnlyList<DeviceInfo> _devices;

    public LenovoRuleEvaluator(SystemInfo system, IReadOnlyList<DeviceInfo> devices)
    {
        _system = system;
        _devices = devices;
    }

    /// <summary>Injectable for tests.</summary>
    public Func<string, bool> FileExists { get; init; } = File.Exists;

    /// <summary>Returns the ProductVersion (or FileVersion) of a file, null when missing. Injectable for tests.</summary>
    public Func<string, string?> FileVersion { get; init; } = path =>
    {
        if (!File.Exists(path)) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        return string.IsNullOrWhiteSpace(info.ProductVersion) ? info.FileVersion : info.ProductVersion;
    };

    /// <summary>
    /// Evaluates a container element such as &lt;Dependencies&gt; or &lt;DetectInstall&gt;: its children are OR-ed,
    /// like any non-And grouping node in LSUClient.
    /// </summary>
    public RuleResult Evaluate(XElement? container)
    {
        if (container is null) return RuleResult.Unknown;
        return Or(container.Elements().Select(EvaluateNode));
    }

    public RuleResult EvaluateNode(XElement node)
    {
        var name = node.Name.LocalName;
        if (name == "And") return And(node.Elements().Select(EvaluateNode));
        if (name == "Not") return Negate(Or(node.Elements().Select(EvaluateNode)));
        if (name.StartsWith('_')) return EvaluateLeaf(node);
        return Or(node.Elements().Select(EvaluateNode)); // "Or" and any other grouping node
    }

    private static RuleResult And(IEnumerable<RuleResult> results)
    {
        var unknown = false;
        foreach (var r in results)
        {
            if (r == RuleResult.False) return RuleResult.False; // short-circuit like LSUClient
            if (r == RuleResult.Unknown) unknown = true;
        }
        return unknown ? RuleResult.Unknown : RuleResult.True;
    }

    private static RuleResult Or(IEnumerable<RuleResult> results)
    {
        var unknown = false;
        foreach (var r in results)
        {
            if (r == RuleResult.True) return RuleResult.True;
            if (r == RuleResult.Unknown) unknown = true;
        }
        return unknown ? RuleResult.Unknown : RuleResult.False;
    }

    private static RuleResult Negate(RuleResult r) => r switch
    {
        RuleResult.True => RuleResult.False,
        RuleResult.False => RuleResult.True,
        _ => RuleResult.Unknown,
    };

    private static RuleResult From(bool b) => b ? RuleResult.True : RuleResult.False;

    private RuleResult EvaluateLeaf(XElement node) => node.Name.LocalName switch
    {
        "_Bios" => Bios(node),
        "_CPUAddressWidth" => From(OemMatching.Like(AddressWidth.ToString(CultureInfo.InvariantCulture),
            ((string?)node.Element("AddressWidth") ?? "").Trim() + "*")),
        "_OS" => Os(node),
        "_OSLang" => From(string.Equals(((string?)node.Element("Lang"))?.Trim(),
            CultureInfo.CurrentUICulture.ThreeLetterWindowsLanguageName, StringComparison.OrdinalIgnoreCase)),
        "_WindowsBuildVersion" => WindowsBuild(node),
        "_PnPID" => PnpId(node),
        "_Driver" => Driver(node),
        "_Firmware" => Firmware(node),
        "_FileExists" => From(FileExists(ExpandPath(node.Value))),
        "_FileVersion" => FileVersionRule(node),
        _ => RuleResult.Unknown,
    };

    private int AddressWidth =>
        string.IsNullOrEmpty(_system.OsArchitecture)
            ? (Environment.Is64BitOperatingSystem ? 64 : 32)
            : _system.OsArchitecture.Contains("64", StringComparison.Ordinal) ? 64 : 32;

    private RuleResult Bios(XElement node)
    {
        var bios = _system.BiosVersion?.Trim();
        if (string.IsNullOrEmpty(bios)) return RuleResult.Unknown;
        return From(node.Elements("Level").Any(l => OemMatching.Like(bios, l.Value.Trim() + "*")));
    }

    private RuleResult Os(XElement node)
    {
        if (_system.OsBuild <= 0) return RuleResult.Unknown;
        var os = _system.IsWindows11 ? "WIN11" : "WIN10";
        return From(node.Elements("OS").Any(e => OemMatching.Like(e.Value.Trim(), os + "*")));
    }

    private RuleResult WindowsBuild(XElement node)
    {
        if (_system.OsBuild <= 0) return RuleResult.Unknown;
        var build = _system.OsBuild.ToString(CultureInfo.InvariantCulture);
        var results = node.Elements("Version").Select(v => LenovoVersionPattern.Test(v.Value, build)).ToList();
        if (results.Contains(RuleResult.True)) return RuleResult.True;
        return results.Contains(RuleResult.Unknown) ? RuleResult.Unknown : RuleResult.False;
    }

    private RuleResult PnpId(XElement node)
    {
        var id = node.Value.Trim();
        if (id.Length == 0) return RuleResult.Unknown;
        return From(_devices.Any(d => d.HardwareIds.Any(h => OemMatching.ContainsLike(h, id))));
    }

    /// <summary>Devices whose hardware IDs match the given Lenovo IDs: exact matches win over wildcard/substring matches.</summary>
    public IReadOnlyList<DeviceInfo> MatchDevices(IReadOnlyCollection<string> ids)
    {
        var exact = _devices.Where(d => d.HardwareIds.Any(h => ids.Any(i => string.Equals(h, i, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (exact.Count > 0) return exact;
        return _devices.Where(d => d.HardwareIds.Any(h => ids.Any(i => OemMatching.ContainsLike(h, i)))).ToList();
    }

    private static readonly HashSet<string> SupportedDriverNodes = ["HardwareID", "Version", "Date", "File"];

    private RuleResult Driver(XElement node)
    {
        var children = node.Elements().Select(e => e.Name.LocalName).ToList();
        if (children.Any(c => !SupportedDriverNodes.Contains(c))) return RuleResult.Unknown;

        var ids = node.Elements("HardwareID").Select(e => e.Value.Trim()).Where(s => s.Length > 0).ToList();
        var versionPattern = ((string?)node.Element("Version"))?.Trim();
        var datePattern = ((string?)node.Element("Date"))?.Trim();

        if (ids.Count > 0)
        {
            var devices = MatchDevices(ids);
            if (devices.Count > 0)
            {
                var allPassed = true;
                foreach (var device in devices)
                {
                    // A matched device without any driver means the package is definitely not installed (LSUClient issue #24).
                    if (device.ProblemCode == 28) return RuleResult.False;

                    if (!string.IsNullOrEmpty(datePattern) &&
                        DateTime.TryParseExact(datePattern, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var lenovoDate) &&
                        OemMatching.NormalizeDriverDate(device.DriverDate) is { } installedDate &&
                        installedDate < lenovoDate.Date)
                        allPassed = false;

                    if (!string.IsNullOrEmpty(versionPattern) && !string.IsNullOrWhiteSpace(device.DriverVersion) &&
                        LenovoVersionPattern.Test(versionPattern, device.DriverVersion) != RuleResult.True)
                        allPassed = false;
                }
                if (allPassed) return RuleResult.True;
            }
        }

        var file = ((string?)node.Element("File"))?.Trim();
        if (!string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(versionPattern))
        {
            var fileVersion = FileVersion(ExpandPath(file));
            return fileVersion is null ? RuleResult.False : LenovoVersionPattern.Test(versionPattern, fileVersion);
        }
        return RuleResult.False;
    }

    private RuleResult Firmware(XElement node)
    {
        var versionNode = node.Element("Version");
        var lenovoVersion = versionNode?.Value.Trim();
        if (string.IsNullOrEmpty(lenovoVersion)) return RuleResult.Unknown;
        var isHex = string.Equals((string?)versionNode!.Attribute("hex2dec"), "True", StringComparison.OrdinalIgnoreCase);
        var ids = node.Elements("HardwareIDs").Select(e => e.Value.Trim()).ToList();
        foreach (var device in _devices)
        {
            if (!ids.Any(i => OemMatching.HasHardwareId(device, i))) continue;
            var first = device.HardwareIds.Count > 0 ? device.HardwareIds[0] : "";
            var idx = first.IndexOf("&REV_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return RuleResult.Unknown;
            var rev = first[(idx + 5)..];
            return LenovoVersionPattern.Test(lenovoVersion, rev,
                isHex ? LenovoVersionPattern.Format.Hex : LenovoVersionPattern.Format.Auto, LenovoVersionPattern.Format.Hex);
        }
        return RuleResult.False;
    }

    private RuleResult FileVersionRule(XElement node)
    {
        var file = ((string?)node.Element("File"))?.Trim();
        var version = ((string?)node.Element("Version"))?.Trim();
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(version)) return RuleResult.Unknown;
        var actual = FileVersion(ExpandPath(file));
        return actual is null ? RuleResult.False : LenovoVersionPattern.Test(version, actual);
    }

    /// <summary>Expands %WINDOWS% and ordinary environment variables in Lenovo file paths.</summary>
    public static string ExpandPath(string path)
    {
        var p = Regex.Replace(path.Trim(), "%WINDOWS%", Environment.GetFolderPath(Environment.SpecialFolder.Windows).Replace("$", "$$"),
            RegexOptions.IgnoreCase);
        return Environment.ExpandEnvironmentVariables(p);
    }
}

/// <summary>
/// Lenovo version patterns: "1.2.3" (exactly equal), "1.2.3^" (greater or equal), "^1.2.3" (less or equal),
/// "1.0^2.0" (range). Port of LSUClient's Test-VersionPattern.
/// </summary>
public static class LenovoVersionPattern
{
    public enum Format { Auto, Dec, Hex }

    private static readonly Regex DecPattern = new(@"^[\d\.]*\^?[\d\.]*$", RegexOptions.Compiled);
    private static readonly Regex HexPattern = new(@"^[\da-fA-F]*\^?[\da-fA-F]*$", RegexOptions.Compiled);
    private static readonly Regex DecValue = new(@"^[\d\.]+$", RegexOptions.Compiled);
    private static readonly Regex HexValue = new(@"^[\da-fA-F]+$", RegexOptions.Compiled);

    public static RuleResult Test(string lenovo, string system, Format lenovoFormat = Format.Auto, Format systemFormat = Format.Auto)
    {
        string? ge = null, le = null, eq = null;
        var l = lenovo.Replace(" ", "");
        if (DecPattern.IsMatch(l) && lenovoFormat != Format.Hex)
        {
            if (l.Contains('^')) { var parts = l.Split('^'); ge = parts[0]; le = parts[1]; }
            else eq = l;
        }
        else if (HexPattern.IsMatch(l) && lenovoFormat != Format.Dec)
        {
            try
            {
                if (l.Contains('^'))
                {
                    var parts = l.Split('^');
                    ge = parts[0].Length > 0 ? Convert.ToUInt32(parts[0], 16).ToString(CultureInfo.InvariantCulture) : "";
                    le = parts[1].Length > 0 ? Convert.ToUInt32(parts[1], 16).ToString(CultureInfo.InvariantCulture) : "";
                }
                else eq = Convert.ToUInt32(l, 16).ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                return RuleResult.Unknown;
            }
        }
        else return RuleResult.Unknown;

        var s = system.Trim();
        var space = s.IndexOf(' ');
        if (space > 0) s = s[..space];
        string sys;
        if (DecValue.IsMatch(s) && systemFormat != Format.Hex) sys = s;
        else if (HexValue.IsMatch(s) && systemFormat != Format.Dec)
        {
            try { sys = Convert.ToUInt32(s, 16).ToString(CultureInfo.InvariantCulture); }
            catch (OverflowException) { return RuleResult.Unknown; }
        }
        else return RuleResult.Unknown;

        if (!string.IsNullOrEmpty(eq))
        {
            var c = Compare(sys, eq);
            if (c is null) return RuleResult.Unknown;
            if (c != 0) return RuleResult.False;
        }
        if (!string.IsNullOrEmpty(le))
        {
            var c = Compare(sys, le);
            if (c is null) return RuleResult.Unknown;
            if (c > 0) return RuleResult.False;
        }
        if (!string.IsNullOrEmpty(ge))
        {
            var c = Compare(sys, ge);
            if (c is null) return RuleResult.Unknown;
            if (c < 0) return RuleResult.False;
        }
        return RuleResult.True;
    }

    /// <summary>Numeric dotted comparison; missing parts count as 0. Null if a part is not a number.</summary>
    internal static int? Compare(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        var len = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < len; i++)
        {
            ulong x = 0, y = 0;
            if (i < pa.Length && pa[i].Length > 0 && !ulong.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out x)) return null;
            if (i < pb.Length && pb[i].Length > 0 && !ulong.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out y)) return null;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }
}
