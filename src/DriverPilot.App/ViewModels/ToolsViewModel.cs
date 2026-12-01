using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Repair;
using DriverPilot.Core.Util;

namespace DriverPilot.App.ViewModels;

public sealed partial class ToolItem : ObservableObject
{
    public ToolItem(RepairTool tool) => Tool = tool;

    public RepairTool Tool { get; }
    public string Name => Tool.Name;
    public string Description => Tool.Description;
    public string Category => Tool.Category;
    public string Duration => Tool.Duration;
    public bool CanRun => !Tool.RequiresAdmin || Elevation.IsAdministrator;
    public string AdminText => Tool.RequiresAdmin && !Elevation.IsAdministrator ? "Yönetici gerekli" : "";

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string? _result;
    [ObservableProperty] private bool? _succeeded;
    [ObservableProperty] private string? _outputPath;
}

public sealed partial class ToolsViewModel : PageViewModel
{
    public ObservableCollection<ToolItem> Tools { get; } = [];

    public ToolsViewModel()
    {
        foreach (var t in RepairCatalog.All()) Tools.Add(new ToolItem(t));
    }

    [RelayCommand]
    private async Task RunAsync(ToolItem? item)
    {
        if (item is null || item.IsRunning) return;
        if (!item.CanRun)
        {
            StatusMessage = $"{item.Name} için uygulamayı yönetici olarak yeniden başlatın (sol alttaki düğme).";
            return;
        }
        item.IsRunning = true;
        item.Result = "Çalışıyor...";
        item.Succeeded = null;
        try
        {
            var r = await item.Tool.RunAsync(dryRun: false, new Progress<string>(m => item.Result = m), State.History);
            item.Succeeded = r.Success;
            item.Result = r.Message + (r.RebootRecommended ? " Bilgisayarı yeniden başlatmanız önerilir." : "");
            item.OutputPath = r.OutputPath;
        }
        catch (Exception ex)
        {
            item.Succeeded = false;
            item.Result = ex.Message;
            Log.Error($"Onarım aracı hatası ({item.Tool.Id})", ex);
        }
        finally
        {
            item.IsRunning = false;
        }
    }

    [RelayCommand]
    private static void OpenOutput(ToolItem? item)
    {
        var path = item?.OutputPath;
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path))) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
