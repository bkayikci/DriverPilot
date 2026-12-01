using System.Net;
using System.Text;
using DriverPilot.Core.Health;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Reports;

public sealed record FleetRow(
    string Computer, string Model, string Os, string? Bios, DateTime? BiosDate,
    int ImportantUpdates, int OptionalUpdates, int BiosUpdates,
    int Critical, int Warnings, int ProblemDevices, long CleanableBytes,
    DateTime ReportTime, string SourceFile)
{
    /// <summary>Higher = needs attention first.</summary>
    public int Score => Critical * 100 + ImportantUpdates * 10 + Warnings * 3 + ProblemDevices * 5 + BiosUpdates * 2;
    public bool IsStale => (DateTime.Now - ReportTime).TotalDays > 14;
}

/// <summary>
/// Serverless fleet overview: each PC writes `dpcli report --out \\share\reports\%COMPUTERNAME%.json`
/// (e.g. from the weekly task), and `dpcli fleet \\share\reports` merges them into one HTML page.
/// </summary>
public static class FleetReport
{
    public static (List<FleetRow> Rows, List<string> Errors) Load(string folder)
    {
        var rows = new List<FleetRow>();
        var errors = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var r = Json.Deserialize<MachineReport>(File.ReadAllText(file));
                if (r?.System is null) { errors.Add($"{Path.GetFileName(file)}: DriverPilot raporu değil"); continue; }
                rows.Add(ToRow(r, file));
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }
        // Keep only the newest report per computer.
        rows = rows.GroupBy(r => r.Computer, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.ReportTime).First())
            .OrderByDescending(r => r.Score).ThenBy(r => r.Computer)
            .ToList();
        return (rows, errors);
    }

    public static FleetRow ToRow(MachineReport r, string file) => new(
        r.System.ComputerName,
        r.System.DisplayName,
        $"{r.System.OsDisplayVersion} ({r.System.OsBuild})",
        r.System.BiosVersion,
        r.System.BiosReleaseDate,
        r.Updates.Count(u => u.Severity != UpdateSeverity.Optional && u.Category != UpdateCategory.Bios),
        r.Updates.Count(u => u.Severity == UpdateSeverity.Optional),
        r.Updates.Count(u => u.Category == UpdateCategory.Bios),
        r.Health.Count(h => h.Status == HealthStatus.Critical),
        r.Health.Count(h => h.Status == HealthStatus.Warning),
        r.ProblemDevices.Count,
        r.Cleanup.Sum(c => c.Bytes),
        r.GeneratedAt,
        Path.GetFileName(file));

    public static string ToHtml(IReadOnlyList<FleetRow> rows, IReadOnlyList<string> errors, string folder)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        var needAttention = rows.Count(r => r.Critical > 0 || r.ImportantUpdates > 0);
        sb.Append($$$"""
            <!doctype html><html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>DriverPilot Filo Özeti</title>
            <style>
            :root{--bg:#f6f7f9;--card:#fff;--text:#1b1f24;--muted:#5b6470;--line:#e3e6ea;--ok:#1a7f37;--warn:#9a6700;--crit:#cf222e}
            @media (prefers-color-scheme:dark){:root{--bg:#0f1216;--card:#171b21;--text:#e6e8eb;--muted:#9aa4af;--line:#2a3038;--ok:#3fb950;--warn:#d29922;--crit:#f85149}}
            body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 "Segoe UI",system-ui,sans-serif}
            main{max-width:1280px;margin:0 auto;padding:24px 16px}
            h1{font-size:22px;margin:0 0 4px}.muted{color:var(--muted)}
            .tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:12px;margin:20px 0}
            .tile{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:14px}.tile b{display:block;font-size:26px}
            .card{background:var(--card);border:1px solid var(--line);border-radius:10px;overflow-x:auto}
            table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:8px 10px;border-bottom:1px solid var(--line);white-space:nowrap}
            th{font-size:12px;color:var(--muted);text-transform:uppercase;letter-spacing:.03em}
            td.n{text-align:right;font-variant-numeric:tabular-nums}
            .ok{color:var(--ok)}.warn{color:var(--warn)}.crit{color:var(--crit);font-weight:600}
            </style></head><body><main>
            <h1>DriverPilot filo özeti</h1>
            <div class="muted">{{{E(folder)}}} · {{{DateTime.Now:dd.MM.yyyy HH:mm}}}</div>
            <div class="tiles">
              <div class="tile"><b>{{{rows.Count}}}</b><span class="muted">bilgisayar</span></div>
              <div class="tile"><b class="{{{(needAttention > 0 ? "warn" : "ok")}}}">{{{needAttention}}}</b><span class="muted">ilgilenilmesi gereken</span></div>
              <div class="tile"><b>{{{rows.Sum(r => r.ImportantUpdates)}}}</b><span class="muted">bekleyen önerilen güncelleme</span></div>
              <div class="tile"><b>{{{rows.Count(r => r.IsStale)}}}</b><span class="muted">14 günden eski rapor</span></div>
            </div>
            <div class="card"><table>
            <tr><th>Bilgisayar</th><th>Model</th><th>Windows</th><th>BIOS</th><th>Önerilen</th><th>İsteğe bağlı</th><th>BIOS günc.</th><th>Kritik</th><th>Uyarı</th><th>Sorunlu aygıt</th><th>Temizlenebilir</th><th>Rapor</th></tr>
            """);
        foreach (var r in rows)
        {
            string Cls(int v, string bad) => v > 0 ? bad : "ok";
            sb.Append($"<tr><td><b>{E(r.Computer)}</b></td><td>{E(r.Model)}</td><td>{E(r.Os)}</td>" +
                      $"<td>{E(r.Bios)} <span class=\"muted\">{r.BiosDate:yyyy}</span></td>" +
                      $"<td class=\"n {Cls(r.ImportantUpdates, "warn")}\">{r.ImportantUpdates}</td>" +
                      $"<td class=\"n muted\">{r.OptionalUpdates}</td>" +
                      $"<td class=\"n\">{r.BiosUpdates}</td>" +
                      $"<td class=\"n {Cls(r.Critical, "crit")}\">{r.Critical}</td>" +
                      $"<td class=\"n {Cls(r.Warnings, "warn")}\">{r.Warnings}</td>" +
                      $"<td class=\"n {Cls(r.ProblemDevices, "warn")}\">{r.ProblemDevices}</td>" +
                      $"<td class=\"n\">{Format.Bytes(r.CleanableBytes)}</td>" +
                      $"<td class=\"{(r.IsStale ? "warn" : "muted")}\">{r.ReportTime:dd.MM.yyyy HH:mm}</td></tr>");
        }
        sb.Append("</table></div>");
        if (errors.Count > 0)
            sb.Append("<p class=\"warn\">Okunamayan dosyalar:<br>" + string.Join("<br>", errors.Select(E)) + "</p>");
        sb.Append("</main></body></html>");
        return sb.ToString();
    }
}
