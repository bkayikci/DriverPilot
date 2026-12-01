using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Health;
using DriverPilot.Core.History;
using DriverPilot.Core.Install;
using DriverPilot.Core.Reports;
using DriverPilot.Core.Tuning;
using DriverPilot.Core.Util;

namespace DriverPilot.App.ViewModels;

// ---------------------------------------------------------------- Performance

public sealed partial class StartupItemViewModel : ObservableObject
{
    private readonly Action<string> _report;
    private bool _suppress;

    public StartupItemViewModel(StartupItem item, Action<string> report)
    {
        Item = item;
        _report = report;
        _isEnabled = item.Enabled;
    }

    public StartupItem Item { get; }
    public string Name => Item.Name;
    public string Location => Item.LocationText;
    public string Command => Item.ExecutablePath ?? Item.Command;
    public bool CanChange => !Item.RequiresAdmin || Elevation.IsAdministrator;

    [ObservableProperty] private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_suppress) return;
        try
        {
            StartupManager.SetEnabled(Item, value);
            AppState.Current.History.Add(new HistoryEntry
            {
                Kind = HistoryKind.StartupChange, Title = $"{Name} {(value ? "etkinleştirildi" : "devre dışı bırakıldı")}", Success = true,
            });
            _report($"{Name} {(value ? "açılışta başlayacak" : "artık açılışta başlamayacak")}.");
        }
        catch (Exception ex)
        {
            _report(ex.Message);
            _suppress = true;
            IsEnabled = !value;
            _suppress = false;
        }
    }
}

public sealed partial class TweakItemViewModel : ObservableObject
{
    private readonly Action<string> _report;
    private bool _suppress;

    public TweakItemViewModel(ITweak tweak, Action<string> report)
    {
        Tweak = tweak;
        _report = report;
        IsAvailable = tweak.IsAvailable;
        _isApplied = IsAvailable && tweak.IsApplied();
    }

    public ITweak Tweak { get; }
    public bool IsAvailable { get; }
    public string Name => Tweak.Name;
    public string Description => Tweak.Description + (Tweak.EffectNote is { } n ? $" {n}" : "");
    public string Category => Tweak.Category;
    public bool CanChange => IsAvailable && (!Tweak.RequiresAdmin || Elevation.IsAdministrator);
    public string AdminText => Tweak.RequiresAdmin && !Elevation.IsAdministrator ? "Yönetici gerekli" : "";

    [ObservableProperty] private bool _isApplied;

    partial void OnIsAppliedChanged(bool value)
    {
        if (_suppress) return;
        try
        {
            if (value) TweakCatalog.Apply(Tweak, AppState.Current.History);
            else TweakCatalog.Revert(Tweak, AppState.Current.History);
            _report($"{Name}: {(value ? "uygulandı" : "geri alındı")}. {Tweak.EffectNote}");
        }
        catch (Exception ex)
        {
            _report(ex.Message);
            _suppress = true;
            IsApplied = !value;
            _suppress = false;
        }
    }
}

public sealed partial class PerformanceViewModel : PageViewModel
{
    public ObservableCollection<StartupItemViewModel> StartupItems { get; } = [];
    public ObservableCollection<TweakItemViewModel> Tweaks { get; } = [];

    [ObservableProperty] private string _startupSummary = "";

    protected override Task LoadAsync() => RefreshAsync();

    [RelayCommand]
    private Task RefreshAsync() => RunBusyAsync(async () =>
    {
        var items = await Task.Run(StartupManager.List);
        var tweaks = await Task.Run(TweakCatalog.All);
        // IsApplied/IsAvailable touch the registry and powercfg; evaluate off the UI thread.
        var tweakVms = await Task.Run(() => tweaks.Select(t => new TweakItemViewModel(t, Report)).ToList());
        StartupItems.Clear();
        foreach (var i in items) StartupItems.Add(new StartupItemViewModel(i, Report));
        Tweaks.Clear();
        foreach (var t in tweakVms) Tweaks.Add(t);
        StartupSummary = $"{items.Count(i => i.Enabled)} / {items.Count} program Windows ile birlikte başlıyor. Kapattığınız programlar silinmez; istediğiniz zaman geri açabilirsiniz.";
    }, "Yüklenemedi");

    private void Report(string message) => StatusMessage = message;
}

// ---------------------------------------------------------------- Health

public sealed partial class HealthViewModel : PageViewModel
{
    public ObservableCollection<HealthCheck> Checks { get; } = [];
    public ObservableCollection<DiskHealth> Disks { get; } = [];

    [ObservableProperty] private string _summary = "";

    protected override Task LoadAsync() => RefreshAsync();

    [RelayCommand]
    private Task RefreshAsync() => RunBusyAsync(async () =>
    {
        // The full check (Windows Update status included) takes ~20 s; say so instead of showing an empty page.
        Summary = "Kontroller yapılıyor: diskler, sürücüler, Windows Update, başlangıç programları... (yaklaşık 20 saniye)";
        var ctx = await State.GetContextAsync();
        var wuTask = WindowsUpdateStatus.QueryAsync();
        var checks = await HealthService.CollectAsync(ctx.System, ctx.Devices);
        checks.Add(WindowsUpdateStatus.ToCheck(await wuTask));
        checks = checks.OrderByDescending(c => c.Status).ToList();
        var disks = await Task.Run(HealthService.ListDisks);
        Checks.Clear();
        foreach (var c in checks) Checks.Add(c);
        Disks.Clear();
        foreach (var d in disks) Disks.Add(d);
        var crit = checks.Count(c => c.Status == HealthStatus.Critical);
        var warn = checks.Count(c => c.Status == HealthStatus.Warning);
        Summary = crit + warn == 0 ? "Her şey yolunda görünüyor." : $"{crit} kritik, {warn} uyarı bulundu.";
    }, "Sağlık kontrolü başarısız");

    [RelayCommand]
    private Task ExportReportAsync() => RunBusyAsync(async () =>
    {
        var ctx = await State.GetContextAsync();
        var cleanup = new List<CleanupAnalysis>();
        foreach (var t in CleanupCatalog.All().Where(t => t is FolderCleanupTarget or RecycleBinTarget))
            cleanup.Add(await t.AnalyzeAsync(CancellationToken.None));
        var report = new MachineReport
        {
            System = ctx.System,
            DeviceCount = ctx.Devices.Count,
            Updates = State.LastScan?.Updates ?? [],
            SkippedUpdates = State.LastScan?.Skipped ?? [],
            ProviderErrors = State.LastScan?.Errors ?? [],
            Health = Checks.ToList(),
            Cleanup = cleanup,
            ProblemDevices = ctx.Devices.Where(d => d.HasProblem).ToList(),
        };
        var path = Path.Combine(AppPaths.Reports, $"{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}.html");
        await File.WriteAllTextAsync(path, report.ToHtml());
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        StatusMessage = $"Rapor kaydedildi: {path}" + (State.LastScan is null ? " (sürücü taraması yapılmadığı için güncellemeler rapora eklenmedi)" : "");
    }, "Rapor oluşturulamadı");
}

// ---------------------------------------------------------------- History

public sealed partial class HistoryViewModel : PageViewModel
{
    public ObservableCollection<HistoryEntry> Entries { get; } = [];

    protected override Task LoadAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Refresh()
    {
        Entries.Clear();
        foreach (var e in State.History.Load()) Entries.Add(e);
        StatusMessage = Entries.Count == 0 ? "Henüz kayıt yok. Yaptığınız her değişiklik burada listelenir." : null;
    }

    [RelayCommand]
    private Task RollbackAsync(HistoryEntry? entry) => RunBusyAsync(async () =>
    {
        if (entry is null) return;
        var engine = new InstallEngine(State.Providers, State.History);
        var r = await engine.RollbackAsync(entry, dryRun: !IsAdmin);
        StatusMessage = (!IsAdmin ? "Yönetici yetkisi olmadan sadece deneme yapıldı. " : "") + r.Message;
        Refresh();
    }, "Geri alma başarısız");

    [RelayCommand]
    private static void OpenLogs() => Process.Start(new ProcessStartInfo(AppPaths.Logs) { UseShellExecute = true });
}

// ---------------------------------------------------------------- Settings

public sealed partial class SettingsViewModel : PageViewModel
{
    [ObservableProperty] private bool _allowBios;
    [ObservableProperty] private bool _allowOptional;
    [ObservableProperty] private bool _createRestorePoint;
    [ObservableProperty] private bool _backupDrivers;
    [ObservableProperty] private double _minimumReleaseAgeDays;

    public string DataFolder => AppPaths.DataRoot;
    public string PolicyFile => AppPaths.PolicyFile;
    public string Version => typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "";

    [ObservableProperty] private bool _backgroundCheckEnabled;
    private bool _loadingBackgroundState;

    protected override async Task LoadAsync()
    {
        var p = State.Policy;
        AllowBios = p.AllowBios;
        AllowOptional = p.AllowOptional;
        CreateRestorePoint = p.CreateRestorePoint;
        BackupDrivers = p.BackupDrivers;
        MinimumReleaseAgeDays = p.MinimumReleaseAgeDays;
        _loadingBackgroundState = true;
        try { BackgroundCheckEnabled = await DriverPilot.Core.Scheduling.BackgroundCheck.IsEnabledAsync(); }
        finally { _loadingBackgroundState = false; }
    }

    partial void OnBackgroundCheckEnabledChanged(bool value)
    {
        if (_loadingBackgroundState) return;
        _ = ApplyBackgroundCheckAsync(value);
    }

    private async Task ApplyBackgroundCheckAsync(bool enable)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        var r = enable
            ? await DriverPilot.Core.Scheduling.BackgroundCheck.EnableAsync(exe)
            : await DriverPilot.Core.Scheduling.BackgroundCheck.DisableAsync();
        if (r.ExitCode == 0)
        {
            StatusMessage = enable
                ? "Haftalık kontrol açıldı: her pazartesi 12:00'de sessizce taranır, yalnızca gerekirse bildirim gösterilir."
                : "Haftalık kontrol kapatıldı.";
            return;
        }
        StatusMessage = $"Zamanlanmış görev ayarlanamadı: {r.StdErr.Trim()} {r.StdOut.Trim()}";
        _loadingBackgroundState = true;
        BackgroundCheckEnabled = !enable;
        _loadingBackgroundState = false;
    }

    [RelayCommand]
    private void Save()
    {
        var p = State.Policy;
        p.AllowBios = AllowBios;
        p.AllowOptional = AllowOptional;
        p.CreateRestorePoint = CreateRestorePoint;
        p.BackupDrivers = BackupDrivers;
        p.MinimumReleaseAgeDays = (int)Math.Max(0, MinimumReleaseAgeDays);
        try
        {
            p.Save();
            StatusMessage = "Ayarlar kaydedildi.";
        }
        catch (Exception ex) { StatusMessage = $"Kaydedilemedi: {ex.Message}"; }
    }

    [RelayCommand]
    private void OpenDataFolder() => Process.Start(new ProcessStartInfo(AppPaths.DataRoot) { UseShellExecute = true });
}
