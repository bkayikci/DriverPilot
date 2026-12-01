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
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private int _progressMax = 1;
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
        var ctx = await State.GetContextAsync(refresh: true);
        LoadDevices(ctx.Devices);
        Summary = "Güncel sürücüler aranıyor (Windows Update ve üretici katalogları)...";
        var service = new ScanService(State.Providers, State.Policy);
        var progress = new Progress<string>(m => Log.Add(m));
        var result = await service.ScanAsync(ctx, progress);
        State.LastScan = result;
        ApplyResult(result);
        State.RaiseScanCompleted();
    }, "Tarama başarısız");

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
        ProgressMax = selected.Count;
        ProgressValue = 0;
        var ctx = await State.GetContextAsync();
        var engine = new InstallEngine(State.Providers, State.History);
        var map = selected.ToDictionary(s => s.Update.Id);
        var progress = new Progress<InstallProgress>(p =>
        {
            ProgressValue = p.Index - 1;
            Log.Add($"[{p.Index}/{p.Total}] {p.Update.Title}: {p.Message}");
        });
        var report = await engine.InstallAsync(selected.Select(s => s.Update).ToList(), ctx, new InstallOptions
        {
            DryRun = DryRun,
            CreateRestorePoint = State.Policy.CreateRestorePoint,
            BackupDrivers = State.Policy.BackupDrivers,
            AllowBios = State.Policy.AllowBios,
        }, progress);
        ProgressValue = ProgressMax;
        foreach (var o in report.Outcomes)
        {
            if (map.TryGetValue(o.Update.Id, out var item))
            {
                item.Succeeded = o.Success;
                item.Result = o.Message;
                if (o.Success && !DryRun) item.IsSelected = false;
            }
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
