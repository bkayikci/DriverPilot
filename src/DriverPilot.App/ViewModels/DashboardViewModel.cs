using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Health;
using DriverPilot.Core.Models;
using DriverPilot.Core.Tuning;
using DriverPilot.Core.Util;

namespace DriverPilot.App.ViewModels;

public sealed partial class DashboardViewModel : PageViewModel
{
    [ObservableProperty] private SystemInfo? _system;
    [ObservableProperty] private string _machineType = "";
    [ObservableProperty] private string _updatesText = "Taranmadı";
    [ObservableProperty] private string _updatesDetail = "Sürücüleri taramak için tıklayın";
    [ObservableProperty] private string _cleanableText = "…";
    [ObservableProperty] private string _cleanableDetail = "Hesaplanıyor";
    [ObservableProperty] private string _healthText = "…";
    [ObservableProperty] private string _healthDetail = "Kontrol ediliyor";
    [ObservableProperty] private string _startupText = "…";
    [ObservableProperty] private string _startupDetail = "";
    [ObservableProperty] private string _gpuText = "";
    [ObservableProperty] private string _memoryText = "";
    [ObservableProperty] private string _biosText = "";
    [ObservableProperty] private string _osText = "";
    [ObservableProperty] private HealthCheck? _topIssue;

    public DashboardViewModel()
    {
        State.ScanCompleted += UpdateScanTile;
    }

    protected override async Task LoadAsync()
    {
        var ctx = await State.GetContextAsync();
        System = ctx.System;
        MachineType = ctx.System.IsVirtualMachine ? "Sanal makine"
            : ctx.System.IsCustomBuild ? "Toplama PC"
            : ctx.System.IsLaptop ? "Dizüstü bilgisayar" : "Masaüstü bilgisayar";
        GpuText = string.Join("\n", ctx.System.Gpus.Select(g => g.Name));
        MemoryText = Format.Bytes(ctx.System.TotalMemoryBytes);
        BiosText = $"{ctx.System.BiosVersion} · {ctx.System.BiosReleaseDate:dd.MM.yyyy}";
        OsText = $"{ctx.System.OsCaption.Replace("Microsoft ", "")} {ctx.System.OsDisplayVersion}";
        UpdateScanTile();

        var cleanupTask = Task.Run(async () =>
        {
            long total = 0;
            foreach (var t in CleanupCatalog.All().Where(t => t.DefaultSelected && t is FolderCleanupTarget && (!t.RequiresAdmin || IsAdmin)))
                total += (await t.AnalyzeAsync(CancellationToken.None)).Bytes;
            return total;
        });
        var healthTask = HealthService.CollectAsync(ctx.System, ctx.Devices);
        var startupTask = Task.Run(StartupManager.List);

        var bytes = await cleanupTask;
        CleanableText = Format.Bytes(bytes);
        CleanableDetail = bytes > 0 ? "Hızlı temizlikle boşaltılabilir" : "Temizlenecek bir şey yok";

        var health = await healthTask;
        var issues = health.Count(h => h.Status >= HealthStatus.Warning);
        HealthText = issues == 0 ? "İyi" : $"{issues} uyarı";
        HealthDetail = issues == 0 ? "Sorun bulunmadı" : health.First(h => h.Status >= HealthStatus.Warning).Title;
        TopIssue = health.FirstOrDefault(h => h.Status >= HealthStatus.Warning);

        var startup = await startupTask;
        var enabled = startup.Count(s => s.Enabled);
        StartupText = enabled.ToString();
        StartupDetail = enabled > 10 ? "Açılışı yavaşlatabilir" : "Makul seviyede";
    }

    private void UpdateScanTile()
    {
        var scan = State.LastScan;
        if (scan is null) return;
        var important = scan.Updates.Count(u => u.Severity != UpdateSeverity.Optional);
        var optional = scan.Updates.Count - important;
        UpdatesText = scan.Updates.Count == 0 ? "Güncel" : $"{important} önerilen";
        UpdatesDetail = scan.Updates.Count == 0
            ? $"Son tarama {scan.GeneratedAt:HH:mm}"
            : $"{optional} isteğe bağlı · son tarama {scan.GeneratedAt:HH:mm}";
    }

    [RelayCommand]
    private void ScanDrivers()
    {
        var drivers = Shell?.Navigate<DriversViewModel>();
        if (drivers is not null && !drivers.IsBusy) _ = drivers.ScanCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void QuickClean()
    {
        var cleanup = Shell?.Navigate<CleanupViewModel>();
        if (cleanup is not null) _ = cleanup.RunQuickCleanAsync();
    }

    [ObservableProperty] private string? _maintenanceResult;

    /// <summary>
    /// The one big button: safe cleanup (only targets allowed in the current mode), then a driver scan, then a
    /// plain-language summary. Never installs anything by itself — installation stays an explicit choice.
    /// </summary>
    [RelayCommand]
    private Task RunMaintenanceAsync() => RunBusyAsync(async () =>
    {
        MaintenanceResult = null;
        StatusMessage = "1/2 Geçici dosyalar temizleniyor...";
        var targets = CleanupCatalog.All().Where(t => t.DefaultSelected && (!t.RequiresAdmin || IsAdmin)).ToList();
        var cleaned = await CleanupCatalog.RunAsync(targets, dryRun: false, new Progress<string>(m => StatusMessage = "1/2 " + m), State.History);
        var freed = cleaned.Sum(r => r.BytesFreed);

        if (State.PolicyError is { } policyError)
        {
            MaintenanceResult = $"{Format.Bytes(freed)} alan boşaltıldı. Politika dosyası geçersiz olduğu için sürücü taraması yapılmadı: {policyError}";
            StatusMessage = null;
            return;
        }
        StatusMessage = "2/2 Sürücüler taranıyor (Windows Update ve üretici kaynakları)...";
        var ctx = await State.GetContextAsync(refresh: true);
        var scan = await new DriverPilot.Core.Scanning.ScanService(State.Providers, State.Policy)
            .ScanAsync(ctx, new Progress<string>(m => StatusMessage = "2/2 " + m));
        State.LastScan = scan;
        State.RaiseScanCompleted();

        var important = scan.Updates.Count(u => u.Severity != UpdateSeverity.Optional);
        MaintenanceResult = $"{Format.Bytes(freed)} alan boşaltıldı. " + (important == 0
            ? "Sürücüleriniz güncel."
            : $"{important} önerilen sürücü güncellemesi bulundu — Sürücüler sayfasından kurabilirsiniz.");
        StatusMessage = null;

        // Refresh the cleanup tile.
        long remaining = 0;
        foreach (var t in CleanupCatalog.All().Where(t => t.DefaultSelected && t is FolderCleanupTarget && (!t.RequiresAdmin || IsAdmin)))
            remaining += (await t.AnalyzeAsync(CancellationToken.None)).Bytes;
        CleanableText = Format.Bytes(remaining);
        CleanableDetail = "Son bakımdan sonra kalan";
    }, "Bakım tamamlanamadı");

    [RelayCommand]
    private void OpenHealth() => Shell?.Navigate<HealthViewModel>();

    [RelayCommand]
    private void OpenCleanup() => Shell?.Navigate<CleanupViewModel>();

    [RelayCommand]
    private void OpenPerformance() => Shell?.Navigate<PerformanceViewModel>();
}
