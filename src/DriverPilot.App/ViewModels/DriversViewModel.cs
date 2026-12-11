using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Install;
using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Scanning;
using DriverPilot.Core.Util;

namespace DriverPilot.App.ViewModels;

public sealed partial class UpdateItem : ObservableObject
{
    public UpdateItem(DriverUpdate update)
    {
        Update = update;
        _isSelected = update.Severity != UpdateSeverity.Optional && update.InstallKind != InstallKind.ManualLink;
    }

    public DriverUpdate Update { get; }
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string? _result;
    [ObservableProperty] private bool? _succeeded;
    /// <summary>Live status while an install batch runs ("Sırada", "İndiriliyor: %45 ...").</summary>
    [ObservableProperty] private string? _progressText;
    /// <summary>True while this update is the one being processed.</summary>
    [ObservableProperty] private bool _isWorking;
    /// <summary>Download percent of this update, when the current step reports one.</summary>
    [ObservableProperty] private double _stepPercent;
    [ObservableProperty] private bool _hasStepPercent;

    /// <summary>Shows a step of this update ("İndiriliyor: %45 ...", "SoftPaq açılıyor...", "Kuruluyor: ...").</summary>
    internal void ShowStep(string message)
    {
        if (Result is not null) return; // already finished; a late step must not hide the result
        IsWorking = true;
        ProgressText = message;
        var percent = DriversViewModel.StepPercent(message);
        HasStepPercent = percent is not null;
        StepPercent = percent ?? 0;
    }

    /// <summary>Shows the final result on the card the moment this update is done.</summary>
    internal void ShowOutcome(InstallOutcome outcome, bool dryRun, bool skipped = false)
    {
        IsWorking = false;
        ProgressText = null;
        HasStepPercent = false;
        Succeeded = outcome.Success;
        var label = !outcome.Success ? (skipped ? "Atlandı" : "Başarısız") : dryRun ? "Deneme tamam" : outcome.RebootRequired ? "Kuruldu (yeniden başlatma gerekli)" : "Kuruldu";
        Result = $"{(outcome.Success ? "✓" : "✗")} {label}: {outcome.Message}";
        if (outcome.Success && !dryRun) IsSelected = false;
    }

    internal void ShowQueued()
    {
        Result = null;
        Succeeded = null;
        IsWorking = false;
        HasStepPercent = false;
        ProgressText = "Sırada bekliyor";
    }

    public bool CanInstall => Update.InstallKind != InstallKind.ManualLink;
    public bool IsManual => Update.InstallKind == InstallKind.ManualLink;
    public string SeverityText => Update.Severity switch
    {
        UpdateSeverity.Critical => "Kritik",
        UpdateSeverity.Recommended => "Önerilen",
        _ => "İsteğe bağlı",
    };
    public string CategoryText => Update.Category switch
    {
        UpdateCategory.Bios => "BIOS",
        UpdateCategory.Firmware => "Firmware",
        UpdateCategory.Application => "Uygulama",
        UpdateCategory.Utility => "Araç",
        _ => "Sürücü",
    };
    public string VersionText =>
        $"{(string.IsNullOrEmpty(Update.CurrentVersion) ? "?" : Update.CurrentVersion)}  →  {Update.NewVersion ?? "yeni sürüm doğrulanamadı"}" +
        (Update.NewDate is { } d ? $"  ({d:dd.MM.yyyy})" : "");
    /// <summary>Manual items need their instructions on the card; installable ones keep it compact.</summary>
    public string? Note => IsManual && !string.IsNullOrWhiteSpace(Update.Description) ? Update.Description : null;
    public string InfoButtonText => IsManual ? "Sayfayı aç" : "Ayrıntılar";
    /// <summary>MSI board BIOS card: offers the USB/M-Flash helper.</summary>
    public bool IsMsiBios => Update.Category == UpdateCategory.Bios && Update.Source == "Anakart" &&
                             string.Equals(Update.Manufacturer, "MSI", StringComparison.OrdinalIgnoreCase);
    public string Subtitle => string.Join(" · ", new[] { Update.Source, Update.DeviceName, Update.SizeBytes > 0 ? Format.Bytes(Update.SizeBytes.Value) : null }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed partial class DeviceItem(DeviceInfo device)
{
    public DeviceInfo Device { get; } = device;
    public string Name => Device.Name;
    public string ClassName => Device.ClassName ?? "";
    public string DriverText => string.Join(" · ", new[] { Device.DriverProvider, Device.DriverVersion, Device.DriverDate?.ToString("dd.MM.yyyy") }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool HasProblem => Device.HasProblem;
    public string Problem => Device.HasProblem ? Device.ProblemDescription : "";
}

public sealed partial class DriversViewModel : PageViewModel
{
    public ObservableCollection<UpdateItem> Updates { get; } = [];
    public ObservableCollection<DeviceItem> Devices { get; } = [];
    public ObservableCollection<string> Log { get; } = [];

    [ObservableProperty] private bool _dryRun;
    [ObservableProperty] private bool _showOptional;
    [ObservableProperty] private bool _hasScanned;
    [ObservableProperty] private string _summary = "Tarama başlatmak için \"Sürücüleri tara\" düğmesine basın.";
    [ObservableProperty] private string? _errorsText;
    // Progress panel shown above the list during a scan or an install.
    [ObservableProperty] private bool _showProgress;
    [ObservableProperty] private string? _progressTitle;
    [ObservableProperty] private string? _progressStep;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private bool _showDevices;
    [ObservableProperty] private string _deviceSummary = "";

    private ScanResult? _lastResult;

    // Dry run is off by default: "Seçilenleri kur" really installs (after elevation and a confirmation dialog).

    protected override async Task LoadAsync()
    {
        var ctx = await State.GetContextAsync();
        LoadDevices(ctx.Devices);
        if (State.LastScan is { } s) ApplyResult(s);
    }

    private void LoadDevices(IReadOnlyList<DeviceInfo> devices)
    {
        Devices.Clear();
        foreach (var d in devices.Where(DeviceInventory.IsInteresting).OrderByDescending(d => d.HasProblem).ThenBy(d => d.ClassName).ThenBy(d => d.Name))
            Devices.Add(new DeviceItem(d));
        var problems = devices.Count(d => d.HasProblem);
        DeviceSummary = $"{Devices.Count} aygıt gösteriliyor (toplam {devices.Count})" + (problems > 0 ? $" · {problems} sorunlu" : " · sorunlu aygıt yok");
    }

    [RelayCommand]
    private Task ScanAsync() => RunBusyAsync(async () =>
    {
        if (State.PolicyError is { } policyError)
        {
            Summary = "Politika dosyası geçersiz olduğu için tarama yapılmadı.";
            StatusMessage = policyError;
            return;
        }
        Log.Clear();
        StatusMessage = null;
        Summary = "Donanım algılanıyor...";
        BeginProgress("Sürücüler taranıyor", "Donanım algılanıyor...");
        try
        {
            var ctx = await State.GetContextAsync(refresh: true);
            LoadDevices(ctx.Devices);
            Summary = "Güncel sürücüler aranıyor (Windows Update ve üretici katalogları)...";
            ProgressStep = "Windows Update ve üretici katalogları kontrol ediliyor (genelde 20-40 saniye)...";
            var service = new ScanService(State.Providers, State.Policy);
            var progress = new Progress<string>(m =>
            {
                Log.Add(m);
                ProgressStep = m;
            });
            var result = await service.ScanAsync(ctx, progress);
            State.LastScan = result;
            ApplyResult(result);
            State.RaiseScanCompleted();
        }
        finally { ShowProgress = false; }
    }, "Tarama başarısız");

    private void BeginProgress(string title, string step)
    {
        ProgressTitle = title;
        ProgressStep = step;
        ProgressPercent = 0;
        ProgressIndeterminate = true;
        ShowProgress = true;
    }

    private static readonly System.Text.RegularExpressions.Regex PercentInMessage = new(@"%(\d{1,3})\b");

    /// <summary>The "%45" of a step message, if it has one.</summary>
    internal static int? StepPercent(string message)
    {
        var m = PercentInMessage.Match(message);
        return m.Success ? Math.Clamp(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 0, 100) : null;
    }

    /// <summary>Overall percent of a batch: finished items plus the current item's download share, if reported.</summary>
    internal static (double Percent, bool HasStepPercent) BatchPercent(int index, int total, string message)
    {
        var step = StepPercent(message);
        return (Math.Clamp((index - 1 + (step ?? 0) / 100.0) / Math.Max(1, total) * 100, 0, 100), step is not null);
    }

    private void ApplyResult(ScanResult result)
    {
        _lastResult = result;
        HasScanned = true;
        RebuildList();
        ErrorsText = result.Errors.Count == 0 ? null : string.Join("\n", result.Errors.Select(e => $"{e.Provider}: {e.Message}"));
    }

    partial void OnShowOptionalChanged(bool value) => RebuildList();

    private void RebuildList()
    {
        if (_lastResult is null) return;
        Updates.Clear();
        foreach (var u in _lastResult.Updates.Where(u => ShowOptional || u.Severity != UpdateSeverity.Optional))
            Updates.Add(new UpdateItem(u));
        var important = _lastResult.Updates.Count(u => u.Severity != UpdateSeverity.Optional);
        var optional = _lastResult.Updates.Count - important;
        Summary = _lastResult.Updates.Count == 0
            ? $"Tüm sürücüler güncel. Kaynaklar: {string.Join(", ", _lastResult.ProvidersUsed)}."
            : $"{important} önerilen, {optional} isteğe bağlı güncelleme bulundu. Kaynaklar: {string.Join(", ", _lastResult.ProvidersUsed)}.";
        if (_lastResult.Skipped.Count > 0)
            Summary += $" Politika nedeniyle {_lastResult.Skipped.Count} güncelleme gizlendi.";
    }

    [RelayCommand]
    private void SelectAll(string? mode)
    {
        foreach (var u in Updates.Where(u => u.CanInstall))
            u.IsSelected = mode == "all" || (mode == "recommended" && u.Update.Severity != UpdateSeverity.Optional);
    }

    [RelayCommand]
    private async Task OpenBiosWizardAsync(UpdateItem? item)
    {
        var ctx = await State.GetContextAsync();
        BiosWizard.Show(ctx.System, item?.Update.InfoUrl);
    }

    /// <summary>Last chance before a real install: lists what will change and the safety net.</summary>
    private bool ConfirmInstall(IReadOnlyList<UpdateItem> selected)
    {
        var lines = selected.Take(6).Select(s => $"• {s.Update.Title}");
        var more = selected.Count > 6 ? $"\n• ... ve {selected.Count - 6} güncelleme daha" : "";
        var safety = string.Join(" ", new[]
        {
            State.Policy.CreateRestorePoint ? "Önce bir sistem geri yükleme noktası oluşturulur." : null,
            State.Policy.BackupDrivers ? "Mevcut sürücüler yedeklenir; Geçmiş sayfasından geri alabilirsiniz." : null,
        }.Where(s => s is not null));
        var answer = System.Windows.MessageBox.Show(
            $"{selected.Count} güncelleme kurulacak:\n\n{string.Join("\n", lines)}{more}\n\n{safety}\n" +
            "Ekran kartı sürücüsü kurulurken ekran birkaç kez kararabilir. Devam edilsin mi?",
            "Sürücüleri kur", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
        return answer == System.Windows.MessageBoxResult.Yes;
    }

    [RelayCommand]
    private Task InstallAsync() => RunBusyAsync(async () =>
    {
        var selected = Updates.Where(u => u.IsSelected && u.CanInstall).ToList();
        if (State.PolicyError is { } policyError) { StatusMessage = $"Politika dosyası geçersiz; kurulum engellendi: {policyError}"; return; }
        if (selected.Count == 0) { StatusMessage = "Kurulacak güncelleme seçilmedi."; return; }
        if (!DryRun && !IsAdmin)
        {
            var restart = System.Windows.MessageBox.Show(
                "Sürücü kurmak için yönetici yetkisi gerekir.\n\nDriverPilot yönetici olarak yeniden başlatılsın mı? " +
                "Tarama yeniden başladıktan sonra kendiliğinden tekrarlanır; kurmak istediklerinizi seçip yeniden \"Seçilenleri kur\"a basın.",
                "DriverPilot", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Information);
            if (restart == System.Windows.MessageBoxResult.Yes) Shell?.RestartElevated("--scan");
            else StatusMessage = "Kurulum yapılmadı. Ne yapılacağını görmek için \"Deneme modu\"nu açabilirsiniz.";
            return;
        }
        if (!DryRun && !ConfirmInstall(selected)) { StatusMessage = "Kurulum iptal edildi."; return; }
        Log.Clear();
        StatusMessage = null;
        foreach (var s in selected) s.ShowQueued();
        BeginProgress($"{selected.Count} güncelleme {(DryRun ? "deneniyor" : "kuruluyor")}",
            DryRun ? "Hazırlanıyor..." : "Hazırlanıyor: sistem geri yükleme noktası oluşturuluyor (bir dakika kadar sürebilir)...");
        var ctx = await State.GetContextAsync();
        var engine = new InstallEngine(State.Providers, State.History);
        var map = selected.ToDictionary(s => s.Update.Id);
        var dryRun = DryRun;
        var done = 0;
        var progress = new Progress<InstallProgress>(p =>
        {
            var position = p.Index > 0 ? $"[{p.Index}/{p.Total}] " : "";
            var mark = p.Outcome is { } o ? (o.Success ? "✓ " : "✗ ") : "";
            // Download percent ticks would flood the log: keep only the first line of each download.
            var isPercentTick = StepPercent(p.Message) is not null && Log.Count > 0 && Log[^1].StartsWith($"{position}{p.Update.Title}: İndiriliyor", StringComparison.Ordinal);
            if (isPercentTick) Log[^1] = $"{position}{p.Update.Title}: {p.Message}";
            else Log.Add($"{position}{p.Update.Title}: {mark}{p.Message}");

            if (!map.TryGetValue(p.Update.Id, out var current)) return;
            if (p.Outcome is { } outcome)
            {
                current.ShowOutcome(outcome, dryRun, skipped: p.Index == 0);
                done++;
                if (p.Index > 0)
                {
                    ProgressPercent = Math.Clamp(p.Index * 100.0 / Math.Max(1, p.Total), 0, 100);
                    ProgressIndeterminate = false;
                }
                ProgressStep = $"{done}/{selected.Count} tamamlandı · son: {p.Update.Title} — {(outcome.Success ? "kuruldu" : p.Index == 0 ? "atlandı" : "başarısız")}";
                return;
            }
            current.ShowStep(p.Message);
            var (percent, _) = BatchPercent(p.Index, p.Total, p.Message);
            ProgressTitle = $"{p.Index}/{p.Total} · {p.Update.Title}";
            ProgressStep = p.Message;
            ProgressPercent = percent;
            ProgressIndeterminate = false;
        });
        InstallReport report;
        try
        {
            report = await engine.InstallAsync(selected.Select(s => s.Update).ToList(), ctx, new InstallOptions
            {
                DryRun = DryRun,
                CreateRestorePoint = State.Policy.CreateRestorePoint,
                BackupDrivers = State.Policy.BackupDrivers,
                AllowBios = State.Policy.AllowBios,
            }, progress);
        }
        finally
        {
            ShowProgress = false;
            foreach (var s in selected)
            {
                s.IsWorking = false;
                s.HasStepPercent = false;
                s.ProgressText = null;
            }
        }
        // Normally every card already shows its result (reported live); this covers any outcome the UI missed.
        foreach (var o in report.Outcomes)
        {
            if (map.TryGetValue(o.Update.Id, out var item) && item.Result is null)
                item.ShowOutcome(o, dryRun);
        }
        if (report.RestorePoint is { } rp) Log.Insert(0, rp.Message);
        StatusMessage = (DryRun ? "Deneme tamamlandı: " : "Kurulum tamamlandı: ") +
                        $"{report.Succeeded} başarılı, {report.Failed} başarısız." +
                        (report.RebootRequired && !DryRun ? " Değişikliklerin tamamlanması için bilgisayarı yeniden başlatın." : "");
    }, "Kurulum başarısız");

    [RelayCommand]
    private static void OpenInfo(UpdateItem? item)
    {
        var url = item?.Update.InfoUrl;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return;
        Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
    }
}
