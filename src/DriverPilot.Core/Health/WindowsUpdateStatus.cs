using DriverPilot.Core.Providers;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Health;

public sealed record WindowsUpdateInfo(int Pending, int Security, DateTime? LastSuccessfulInstall, string? Error);

/// <summary>Pending Windows (software) updates and last successful install, via the Windows Update Agent API.</summary>
public static class WindowsUpdateStatus
{
    public static Task<WindowsUpdateInfo> QueryAsync(CancellationToken ct = default) =>
        StaThread.Run(() =>
        {
            DateTime? last = null;
            try
            {
                dynamic au = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate")!)!;
                object? v = au.Results.LastInstallationSuccessDate;
                if (v is DateTime d && d.Year > 2000) last = d.ToLocalTime();
            }
            catch (Exception ex) { Log.Debug($"WU son kurulum tarihi okunamadı: {ex.Message}"); }

            try
            {
                dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session")!)!;
                session.ClientApplicationID = "DriverPilot";
                dynamic searcher = session.CreateUpdateSearcher();
                dynamic result = searcher.Search("IsInstalled=0 and Type='Software' and IsHidden=0");
                int count = result.Updates.Count;
                var security = 0;
                for (var i = 0; i < count; i++)
                {
                    dynamic u = result.Updates.Item(i);
                    string? severity = null;
                    try { severity = u.MsrcSeverity as string; } catch { /* not set */ }
                    if (!string.IsNullOrEmpty(severity)) security++;
                }
                return new WindowsUpdateInfo(count, security, last, null);
            }
            catch (Exception ex)
            {
                return new WindowsUpdateInfo(0, 0, last, ex.Message);
            }
        }, ct);

    public static HealthCheck ToCheck(WindowsUpdateInfo info)
    {
        if (info.Error is not null)
            return new HealthCheck("windows-update", "Windows Update", HealthStatus.Info, $"Durum okunamadı: {info.Error}");
        var age = info.LastSuccessfulInstall is { } d ? (DateTime.Now - d).TotalDays : (double?)null;
        var status = info.Security > 0 || age > 45 ? HealthStatus.Warning
            : info.Pending > 0 ? HealthStatus.Info : HealthStatus.Ok;
        var lastText = info.LastSuccessfulInstall is { } l ? $"son kurulum {l:dd.MM.yyyy}" : "son kurulum tarihi bilinmiyor";
        var msg = info.Pending == 0
            ? $"Bekleyen güncelleme yok ({lastText})."
            : $"{info.Pending} bekleyen güncelleme{(info.Security > 0 ? $", {info.Security} tanesi güvenlik" : "")} ({lastText}).";
        return new HealthCheck("windows-update", "Windows Update", status, msg,
            status == HealthStatus.Ok ? null : "Ayarlar > Windows Update'ten güncellemeleri yükleyin.");
    }
}
