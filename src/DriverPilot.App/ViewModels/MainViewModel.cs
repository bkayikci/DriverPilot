using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Util;
using Wpf.Ui.Controls;

namespace DriverPilot.App.ViewModels;

public abstract partial class PageViewModel : ObservableObject
{
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public AppState State => AppState.Current;
    public bool IsAdmin => State.IsAdmin;
    public MainViewModel? Shell { get; set; }

    private bool _loaded;

    /// <summary>Called every time the page is shown; first call triggers <see cref="LoadAsync"/>.</summary>
    public async Task OnNavigatedToAsync()
    {
        if (_loaded) return;
        _loaded = true;
        try { await LoadAsync(); }
        catch (Exception ex)
        {
            Log.Error($"{GetType().Name} yüklenemedi", ex);
            StatusMessage = $"Hata: {ex.Message}";
        }
    }

    protected virtual Task LoadAsync() => Task.CompletedTask;

    protected async Task RunBusyAsync(Func<Task> work, string? errorPrefix = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await work(); }
        catch (UnauthorizedAccessException ex) { StatusMessage = ex.Message; }
        catch (OperationCanceledException) { StatusMessage = "İşlem iptal edildi."; }
        catch (Exception ex)
        {
            Log.Error(errorPrefix ?? "İşlem başarısız", ex);
            StatusMessage = $"{errorPrefix ?? "Hata"}: {ex.Message}";
        }
        finally { IsBusy = false; }
    }
}

public sealed class NavItem
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required SymbolRegular Icon { get; init; }
    public required Func<PageViewModel> Factory { get; init; }
    private PageViewModel? _vm;
    public PageViewModel ViewModel => _vm ??= Factory();
}

public sealed partial class MainViewModel : ObservableObject
{
    public ObservableCollection<NavItem> NavItems { get; }

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private PageViewModel? _currentPage;

    public bool IsAdmin => AppState.Current.IsAdmin;
    public string AppVersion => $"Sürüm {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    public MainViewModel()
    {
        NavItems =
        [
            new NavItem { Key = "dashboard", Title = "Genel bakış", Icon = SymbolRegular.Home24, Factory = () => new DashboardViewModel() },
            new NavItem { Key = "drivers", Title = "Sürücüler", Icon = SymbolRegular.ArrowSync24, Factory = () => new DriversViewModel() },
            new NavItem { Key = "cleanup", Title = "Temizlik", Icon = SymbolRegular.Broom24, Factory = () => new CleanupViewModel() },
            new NavItem { Key = "performance", Title = "Performans", Icon = SymbolRegular.TopSpeed24, Factory = () => new PerformanceViewModel() },
            new NavItem { Key = "health", Title = "Sağlık", Icon = SymbolRegular.HeartPulse24, Factory = () => new HealthViewModel() },
            new NavItem { Key = "tools", Title = "Onarım araçları", Icon = SymbolRegular.Wrench24, Factory = () => new ToolsViewModel() },
            new NavItem { Key = "history", Title = "Geçmiş", Icon = SymbolRegular.History24, Factory = () => new HistoryViewModel() },
            new NavItem { Key = "settings", Title = "Ayarlar", Icon = SymbolRegular.Settings24, Factory = () => new SettingsViewModel() },
        ];
        SelectedNav = NavItems[0];
    }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null) return;
        var vm = value.ViewModel;
        vm.Shell = this;
        CurrentPage = vm;
        _ = vm.OnNavigatedToAsync();
    }

    public T Navigate<T>() where T : PageViewModel
    {
        var item = NavItems.First(n => n.ViewModel is T);
        SelectedNav = item;
        return (T)item.ViewModel;
    }

    public void Navigate(string key)
    {
        var item = NavItems.FirstOrDefault(n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (item is not null) SelectedNav = item;
    }

    [RelayCommand]
    private void RestartAsAdmin() => RestartElevated(null);

    /// <summary>Restarts elevated on the current page; <paramref name="extraArgs"/> e.g. "--scan" repeats the driver scan.</summary>
    public void RestartElevated(string? extraArgs)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, $"--page {SelectedNav?.Key ?? "dashboard"} {extraArgs}".Trim())
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // User cancelled the UAC prompt; keep running without elevation.
        }
    }
}
