using System.Net;
using System.Text;
using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Health;
using DriverPilot.Core.Models;
using DriverPilot.Core.Scanning;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Reports;

/// <summary>Everything IT needs about one machine, serializable to JSON and renderable to a standalone HTML page.</summary>
public sealed class MachineReport
{
    public string Tool { get; init; } = "DriverPilot";
    public string ToolVersion { get; init; } = typeof(MachineReport).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    public DateTime GeneratedAt { get; init; } = DateTime.Now;
    public required SystemInfo System { get; init; }
    public List<DriverUpdate> Updates { get; init; } = [];
    public List<SkippedUpdate> SkippedUpdates { get; init; } = [];
    public List<ProviderError> ProviderErrors { get; init; } = [];
    public List<HealthCheck> Health { get; init; } = [];
    public List<CleanupAnalysis> Cleanup { get; init; } = [];
    public List<DeviceInfo> ProblemDevices { get; init; } = [];
    public int DeviceCount { get; init; }

    public string ToJson() => Json.Serialize(this);

    public string ToHtml()
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        sb.Append($$$"""
            <!doctype html><html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>DriverPilot Raporu - {{{E(System.ComputerName)}}}</title>
            <style>
            :root{--bg:#f6f7f9;--card:#fff;--text:#1b1f24;--muted:#5b6470;--line:#e3e6ea;--ok:#1a7f37;--info:#0969da;--warn:#9a6700;--crit:#cf222e}
            @media (prefers-color-scheme:dark){:root{--bg:#0f1216;--card:#171b21;--text:#e6e8eb;--muted:#9aa4af;--line:#2a3038}}
            body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 "Segoe UI",system-ui,sans-serif}
            main{max-width:1100px;margin:0 auto;padding:24px 16px}
            h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 8px}
            .muted{color:var(--muted)}.card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:16px;overflow-x:auto}
            table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:6px 8px;border-bottom:1px solid var(--line);vertical-align:top}
            th{font-weight:600;color:var(--muted);font-size:12px;text-transform:uppercase;letter-spacing:.03em}
            .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:12px}
            .kv b{display:block;font-size:12px;color:var(--muted);font-weight:600}
            .s-Ok{color:var(--ok)}.s-Info{color:var(--info)}.s-Warning{color:var(--warn)}.s-Critical{color:var(--crit)}
            .pill{display:inline-block;padding:1px 8px;border-radius:99px;border:1px solid var(--line);font-size:12px}
            </style></head><body><main>
            <h1>{{{E(System.DisplayName)}}}</h1>
            <div class="muted">{{{E(System.ComputerName)}}} · {{{GeneratedAt:dd.MM.yyyy HH:mm}}} · {{{E(Tool)}}} {{{E(ToolVersion)}}}</div>
            <h2>Sistem</h2><div class="card grid">
            """);
        void Kv(string k, string? v) => sb.Append($"<div class=\"kv\"><b>{E(k)}</b>{E(v)}</div>");
        Kv("Üretici / Model", $"{System.Manufacturer} {System.ProductName ?? System.Model}");
        Kv("Anakart", $"{System.BaseBoardManufacturer} {System.BaseBoardProduct}");
        Kv("BIOS", $"{System.BiosVersion} ({System.BiosReleaseDate:dd.MM.yyyy})");
        Kv("İşletim sistemi", $"{System.OsCaption} {System.OsDisplayVersion} (build {System.OsBuild})");
        Kv("İşlemci", System.CpuName);
        Kv("Bellek", Format.Bytes(System.TotalMemoryBytes));
        Kv("Ekran kartı", string.Join(", ", System.Gpus.Select(g => $"{g.Name} ({g.DriverVersion})")));
        Kv("Aygıt sayısı", DeviceCount.ToString());
        sb.Append("</div>");

        sb.Append($"<h2>Sürücü güncellemeleri ({Updates.Count})</h2><div class=\"card\">");
        if (Updates.Count == 0) sb.Append("<span class=\"s-Ok\">Bulunan güncelleme yok.</span>");
        else
        {
            sb.Append("<table><tr><th>Güncelleme</th><th>Kaynak</th><th>Tür</th><th>Mevcut</th><th>Yeni</th></tr>");
            foreach (var u in Updates)
                sb.Append($"<tr><td>{E(u.Title)}<div class=\"muted\">{E(u.DeviceName)}</div></td><td>{E(u.Source)}</td><td><span class=\"pill\">{u.Category}</span></td><td>{E(u.CurrentVersion)}</td><td>{E(u.NewVersion)} {u.NewDate:dd.MM.yyyy}</td></tr>");
            sb.Append("</table>");
        }
        if (ProviderErrors.Count > 0)
            sb.Append("<p class=\"s-Warning\">" + string.Join("<br>", ProviderErrors.Select(e => E($"{e.Provider}: {e.Message}"))) + "</p>");
        sb.Append("</div>");

        sb.Append("<h2>Sağlık</h2><div class=\"card\"><table><tr><th>Durum</th><th>Kontrol</th><th>Sonuç</th><th>Öneri</th></tr>");
        foreach (var h in Health)
            sb.Append($"<tr><td class=\"s-{h.Status}\">{StatusText(h.Status)}</td><td>{E(h.Title)}</td><td>{E(h.Message)}</td><td class=\"muted\">{E(h.Recommendation)}</td></tr>");
        sb.Append("</table></div>");

        if (Cleanup.Count > 0)
        {
            sb.Append($"<h2>Temizlenebilir alan ({Format.Bytes(Cleanup.Sum(c => c.Bytes))})</h2><div class=\"card\"><table><tr><th>Hedef</th><th>Boyut</th><th>Öğe</th></tr>");
            foreach (var c in Cleanup.Where(c => c.Bytes > 0 || c.Items > 0))
                sb.Append($"<tr><td>{E(c.TargetId)}</td><td>{Format.Bytes(c.Bytes)}</td><td>{c.Items}</td></tr>");
            sb.Append("</table></div>");
        }

        if (ProblemDevices.Count > 0)
        {
            sb.Append("<h2>Sorunlu aygıtlar</h2><div class=\"card\"><table><tr><th>Aygıt</th><th>Sorun</th><th>Kimlik</th></tr>");
            foreach (var d in ProblemDevices)
                sb.Append($"<tr><td>{E(d.Name)}</td><td class=\"s-Warning\">{E(d.ProblemDescription)}</td><td class=\"muted\">{E(d.HardwareIds.FirstOrDefault() ?? d.InstanceId)}</td></tr>");
            sb.Append("</table></div>");
        }
        sb.Append("</main></body></html>");
        return sb.ToString();
    }

    public static string StatusText(HealthStatus s) => s switch
    {
        HealthStatus.Ok => "İyi",
        HealthStatus.Info => "Bilgi",
        HealthStatus.Warning => "Uyarı",
        HealthStatus.Critical => "Kritik",
        _ => s.ToString(),
    };
}
