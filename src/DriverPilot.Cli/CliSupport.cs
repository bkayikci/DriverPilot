namespace DriverPilot.Cli;

/// <summary>Documented exit codes for scripting / Intune / SCCM detection.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int Error = 1;
    public const int UpdatesAvailable = 2;
    public const int PartialFailure = 4;
    public const int NotElevated = 5;
    public const int InvalidArguments = 87;
    public const int Cancelled = 1223;
    public const int RebootRequired = 3010;
}

public sealed class CliArgs
{
    private readonly List<string> _args;

    public CliArgs(string[] args) => _args = args.ToList();

    public string? Command => Positional.FirstOrDefault();
    public IReadOnlyList<string> Positional => _args.Where((a, i) => !a.StartsWith("--") && !IsOptionValue(i)).ToList();
    public string? Sub => Positional.Skip(1).FirstOrDefault();
    public string? Arg(int index) => Positional.Skip(index).FirstOrDefault();

    public bool Has(string flag) => _args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    public string? Value(string option)
    {
        var i = _args.FindIndex(a => a.Equals(option, StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < _args.Count) return _args[i + 1];
        var eq = _args.FirstOrDefault(a => a.StartsWith(option + "=", StringComparison.OrdinalIgnoreCase));
        return eq?[(option.Length + 1)..];
    }

    public IReadOnlyList<string> List(string option) =>
        (Value(option) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static readonly string[] ValueOptions = ["--out", "--policy", "--targets", "--id", "--format", "--source", "--home", "--day", "--time", "--drive"];

    private bool IsOptionValue(int index) =>
        index > 0 && ValueOptions.Contains(_args[index - 1], StringComparer.OrdinalIgnoreCase);
}

public static class Out
{
    public static bool Json { get; set; }

    public static void Line(string s = "") { if (!Json) Console.WriteLine(s); }
    public static void Title(string s)
    {
        if (Json) return;
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(s);
        Console.ResetColor();
    }
    public static void Color(string s, ConsoleColor c)
    {
        if (Json) return;
        Console.ForegroundColor = c;
        Console.WriteLine(s);
        Console.ResetColor();
    }
    public static void Ok(string s) => Color(s, ConsoleColor.Green);
    public static void Warn(string s) => Color(s, ConsoleColor.Yellow);
    public static void Error(string s)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine(s);
        Console.ResetColor();
    }

    public static void Table(IEnumerable<string[]> rows, params string[] headers)
    {
        if (Json) return;
        var all = new List<string[]> { headers };
        all.AddRange(rows);
        var widths = Enumerable.Range(0, headers.Length)
            .Select(i => Math.Min(60, all.Max(r => (i < r.Length ? r[i] ?? "" : "").Length)))
            .ToArray();
        for (var r = 0; r < all.Count; r++)
        {
            var cells = all[r].Select((c, i) => Fit(c ?? "", widths[i]).PadRight(widths[i]));
            if (r == 0) Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine("  " + string.Join("  ", cells).TrimEnd());
            if (r == 0) Console.ResetColor();
        }
    }

    private static string Fit(string s, int w) => s.Length <= w ? s : s[..(w - 1)] + "…";
}

/// <summary>IProgress that reports synchronously so console lines stay in order (Progress&lt;T&gt; posts to the thread pool).</summary>
public sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
