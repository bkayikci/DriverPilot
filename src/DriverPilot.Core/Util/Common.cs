using System.Globalization;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriverPilot.Core.Util;

public static class Elevation
{
    public static bool IsAdministrator
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static void Require(string operation)
    {
        if (!IsAdministrator)
            throw new UnauthorizedAccessException($"'{operation}' işlemi yönetici yetkisi gerektirir. Uygulamayı yönetici olarak çalıştırın.");
    }
}

public static class AppPaths
{
    public static string DataRoot { get; set; } = DefaultRoot();

    private static string DefaultRoot()
    {
        var env = Environment.GetEnvironmentVariable("DRIVERPILOT_HOME");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        var baseDir = Elevation.IsAdministrator
            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(baseDir, "DriverPilot");
    }

    /// <summary>Machine-wide folder used by elevated runs and the SYSTEM task (ACL-protected, see <see cref="SecureStore"/>).</summary>
    public static string MachineRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DriverPilot");

    /// <summary>Per-user folder; also used for per-user state while elevated (HKCU tweak originals).</summary>
    public static string UserRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriverPilot");

    public static string Logs => Ensure("Logs");
    public static string Backups => Ensure("Backups");
    public static string Downloads => Ensure("Downloads");
    public static string Cache => Ensure("Cache");
    public static string Reports => Ensure("Reports");
    public static string HistoryFile => Path.Combine(Ensure(""), "history.json");
    public static string PolicyFile => Path.Combine(Ensure(""), "policy.json");

    /// <summary>
    /// Tweak originals are per user and must survive switching between normal and elevated mode,
    /// so they always live in the user's profile.
    /// </summary>
    public static string TweakStateFile
    {
        get
        {
            Directory.CreateDirectory(UserRoot);
            return Path.Combine(UserRoot, "tweaks.json");
        }
    }

    /// <summary>Policy lookup order: IT-managed machine policy first, then the user's own settings.</summary>
    public static IEnumerable<string> PolicyCandidates =>
        new[] { Path.Combine(MachineRoot, "policy.json"), Path.Combine(UserRoot, "policy.json") }.Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>History is read from both the machine and the user folder so nothing disappears after elevating.</summary>
    public static IEnumerable<string> HistoryCandidates =>
        new[] { Path.Combine(MachineRoot, "history.json"), Path.Combine(UserRoot, "history.json") }.Distinct(StringComparer.OrdinalIgnoreCase);

    private static string Ensure(string sub)
    {
        if (Elevation.IsAdministrator && string.Equals(Path.GetFullPath(DataRoot).TrimEnd('\\'), Path.GetFullPath(MachineRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            SecureStore.EnsureSecured(DataRoot);
        var p = string.IsNullOrEmpty(sub) ? DataRoot : Path.Combine(DataRoot, sub);
        Directory.CreateDirectory(p);
        return p;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        double v = bytes;
        var i = 0;
        while (Math.Abs(v) >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : string.Format(CultureInfo.InvariantCulture, "{0:0.#} {1}", v, Units[i]);
    }

    public static string Bytes(ulong bytes) => Bytes((long)Math.Min(bytes, long.MaxValue));
}
