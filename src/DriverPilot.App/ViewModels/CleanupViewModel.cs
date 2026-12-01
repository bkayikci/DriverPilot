using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Util;

namespace DriverPilot.App.ViewModels;

public sealed partial class CleanupItem : ObservableObject
{
    private readonly Action _changed;

    public CleanupItem(ICleanupTarget target, bool isAdmin, Action changed)
    {
        Target = target;
        _changed = changed;
        CanRun = !target.RequiresAdmin || isAdmin;
        _isSelected = target.DefaultSelected && CanRun;
    }

    public ICleanupTarget Target { get; }
    public bool CanRun { get; }
    public string Name => Target.Name;
    public string Description => Target.Description;
    public string RiskText => Target.Risk switch
    {
        CleanupRisk.Safe => "Güvenli",
        CleanupRisk.Moderate => "Dikkat",
        _ => "İleri düzey",
    };
    public string AdminText => Target.RequiresAdmin ? (CanRun ? "Yönetici" : "Yönetici gerekli") : "";

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private long _bytes;
    [ObservableProperty] private string _sizeText = "…";
    [ObservableProperty] private string? _result;

    partial void OnIsSelectedChanged(bool value) => _changed();

    public void SetAnalysis(CleanupAnalysis a)
    {
        Bytes = a.Bytes;
        SizeText = Target is ComponentStoreTarget ? "—" : Target is GhostDeviceCleanupTarget ? (a.Items == 0 ? "Yok" : $"{a.Items} aygıt") : a.Items == 0 ? "Boş" : $"{Format.Bytes(a.Bytes)} · {a.Items} öğe";
    }
}

public sealed partial class CleanupViewModel : PageViewModel
{
    public ObservableCollection<CleanupItem> Items { get; } = [];
    public ObservableCollection<ObsoletePackage> ObsoleteDrivers { get; } = [];

    [ObservableProperty] private string _totalText = "…";
    [ObservableProperty] private bool _dryRun;
    [ObservableProperty] private string? _lastResult;

    public CleanupViewModel()
    {
        DryRun = false;
        foreach (var t in CleanupCatalog.All())
            Items.Add(new CleanupItem(t, IsAdmin, UpdateTotal));
    }

    protected override Task LoadAsync() => AnalyzeAsync();

    /// <summary>Dashboard one-click: wait for the analysis, select the safe targets and clean them.</summary>
    public async Task RunQuickCleanAsync()
    {
        await OnNavigatedToAsync();
        while (IsBusy) await Task.Delay(200);
        SelectSafe();
        DryRun = false;
        await CleanCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private Task AnalyzeAsync() => RunBusyAsync(async () =>
    {
        StatusMessage = "Analiz ediliyor...";
        foreach (var item in Items)
        {
            item.SizeText = "…";
            try { item.SetAnalysis(await item.Target.AnalyzeAsync(CancellationToken.None)); }
            catch (Exception ex) { item.SizeText = "Okunamadı"; Log.Debug($"Analiz {item.Target.Id}: {ex.Message}"); }
        }
        ObsoleteDrivers.Clear();
        if (Items.FirstOrDefault(i => i.Target is DriverStoreCleanupTarget)?.Target is DriverStoreCleanupTarget ds)
            foreach (var o in ds.LastAnalysis) ObsoleteDrivers.Add(o);
        UpdateTotal();
        StatusMessage = null;
    }, "Analiz başarısız");

    private void UpdateTotal()
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        TotalText = $"{Format.Bytes(selected.Sum(i => i.Bytes))} seçili ({selected.Count} hedef)";
    }

    [RelayCommand]
    private void SelectSafe()
    {
        foreach (var i in Items) i.IsSelected = i.Target.DefaultSelected && i.CanRun;
    }

    [RelayCommand]
    private Task CleanAsync() => RunBusyAsync(async () =>
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) { StatusMessage = "Temizlenecek hedef seçilmedi."; return; }
        var blocked = selected.Where(i => !i.CanRun).ToList();
        if (blocked.Count > 0 && !DryRun)
        {
            StatusMessage = $"{string.Join(", ", blocked.Select(b => b.Name))} için yönetici yetkisi gerekiyor.";
            return;
        }
        StatusMessage = DryRun ? "Deneme modu: hesaplanıyor..." : "Temizleniyor...";
        var results = await CleanupCatalog.RunAsync(selected.Select(s => s.Target), DryRun,
            new Progress<string>(m => StatusMessage = m), State.History);
        foreach (var r in results)
        {
            var item = Items.First(i => i.Target.Id == r.TargetId);
            item.Result = $"{(DryRun ? "Silinecek" : "Silindi")}: {Format.Bytes(r.BytesFreed)}" +
                          (r.ItemsSkipped > 0 ? $" · {r.ItemsSkipped} kullanımda" : "") +
                          (r.Message is not null && r.ItemsSkipped == 0 ? $" · {r.Message}" : "");
        }
        var total = results.Sum(r => r.BytesFreed);
        LastResult = DryRun
            ? $"Deneme modu: {Format.Bytes(total)} boşaltılabilir. Hiçbir dosya silinmedi."
            : $"{Format.Bytes(total)} alan boşaltıldı.";
        StatusMessage = null;
        IsBusy = false;
        await AnalyzeAsync();
    }, "Temizlik başarısız");
}
