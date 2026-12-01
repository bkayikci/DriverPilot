using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriverPilot.Core.Models;

/// <summary>Four-part driver version (a.b.c.d) with tolerant parsing and ordinal comparison.</summary>
[JsonConverter(typeof(DriverVersionJsonConverter))]
public readonly struct DriverVersion : IComparable<DriverVersion>, IEquatable<DriverVersion>
{
    private readonly long[] _parts;

    private DriverVersion(long[] parts, string raw)
    {
        _parts = parts;
        Raw = raw;
    }

    public string Raw { get; }
    public bool IsEmpty => _parts is null || _parts.Length == 0;
    public IReadOnlyList<long> Parts => _parts ?? [];

    public static DriverVersion Empty => default;

    public static DriverVersion Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;
        var raw = text.Trim();
        var parts = new List<long>();
        foreach (var piece in raw.Split(['.', ',', '-', '_', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            // Take leading digits only ("A07" -> 7 is wrong for BIOS letters, so letters are mapped separately).
            var digits = new string(piece.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length > 0 && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                parts.Add(n);
            }
            else if (piece.Length > 0 && char.IsLetter(piece[0]))
            {
                // Dell style "A07": letter prefix then number.
                var rest = new string(piece.Skip(1).TakeWhile(char.IsDigit).ToArray());
                parts.Add(rest.Length > 0 && long.TryParse(rest, out var r) ? r : 0);
            }
            if (parts.Count == 6) break;
        }
        return parts.Count == 0 ? new DriverVersion([], raw) : new DriverVersion(parts.ToArray(), raw);
    }

    public int CompareTo(DriverVersion other)
    {
        var a = _parts ?? [];
        var b = other._parts ?? [];
        var len = Math.Max(a.Length, b.Length);
        for (var i = 0; i < len; i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public bool Equals(DriverVersion other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is DriverVersion v && Equals(v);
    public override int GetHashCode() => string.Join('.', Parts).GetHashCode();
    public override string ToString() => IsEmpty ? (Raw ?? "") : string.Join('.', _parts);

    public static bool operator <(DriverVersion a, DriverVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(DriverVersion a, DriverVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(DriverVersion a, DriverVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(DriverVersion a, DriverVersion b) => a.CompareTo(b) >= 0;
    public static bool operator ==(DriverVersion a, DriverVersion b) => a.Equals(b);
    public static bool operator !=(DriverVersion a, DriverVersion b) => !a.Equals(b);

    /// <summary>Parses an INF DriverVer value such as "04/05/2024 2.2.0.133" or "04/05/2024,2.2.0.133".</summary>
    public static (DateTime? Date, DriverVersion Version) ParseDriverVer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, Empty);
        var pieces = text.Split([' ', ','], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        DateTime? date = null;
        if (pieces.Length > 0 && DateTime.TryParseExact(pieces[0], ["MM/dd/yyyy", "M/d/yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            date = d;
            return (date, pieces.Length > 1 ? Parse(pieces[1]) : Empty);
        }
        return (null, Parse(text));
    }

    /// <summary>
    /// Compares a candidate driver with the installed one. Windows ranks same-signature drivers by date first,
    /// then by version, so we do the same.
    /// </summary>
    public static bool IsNewer(DateTime? candidateDate, DriverVersion candidate, DateTime? installedDate, DriverVersion installed)
    {
        if (candidateDate is { } cd && installedDate is { } id && cd.Date != id.Date)
            return cd.Date > id.Date;
        if (!candidate.IsEmpty && !installed.IsEmpty)
            return candidate > installed;
        return candidateDate is not null && installedDate is null;
    }
}

internal sealed class DriverVersionJsonConverter : JsonConverter<DriverVersion>
{
    public override DriverVersion Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DriverVersion.Parse(reader.GetString());

    public override void Write(Utf8JsonWriter writer, DriverVersion value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.IsEmpty ? value.Raw : value.ToString());
}
