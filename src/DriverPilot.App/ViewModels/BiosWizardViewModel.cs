using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverPilot.Core.Bios;
using DriverPilot.Core.Models;

namespace DriverPilot.App.ViewModels;

/// <summary>
/// Guides an MSI BIOS update: find/verify the downloaded zip, copy the image to a FAT32 USB stick and show the M-Flash
/// steps. Flashing itself happens in the firmware; nothing here writes to the BIOS or formats a drive.
/// </summary>
public sealed partial class BiosWizardViewModel : ObservableObject
{
    private readonly SystemInfo _system;

    public BiosWizardViewModel(SystemInfo system, string? supportUrl)
    {
        _system = system;
        SupportUrl = supportUrl;
        var found = MsiBiosPackage.FindCandidates(system).FirstOrDefault();
        if (found is not null) Load(found);
        RefreshDrives();
    }

    public string BoardText => $"{_system.BaseBoardProduct} · kurulu BIOS {_system.BiosVersion}" +
                               (_system.BiosReleaseDate is { } d ? $" ({d:dd.MM.yyyy})" : "");
    public string? SupportUrl { get; }
    public ObservableCollection<BiosCheck> Checks { get; } = [];
    public ObservableCollection<UsbDrive> Drives { get; } = [];
    public ObservableCollection<string> Steps { get; } = [];

    [ObservableProperty] private string? _zipPath;
    [ObservableProperty] private string? _releaseNotes;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private string? _driveProblem;
    [ObservableProperty] private bool _isDone;
    /// <summary>Settings recorded right before the update, shown as "set these again afterwards".</summary>
    [ObservableProperty] private string? _savedSettings;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    private BiosPackageInfo? _package;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    private UsbDrive? _selectedDrive;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    private bool _isBusy;

    public bool HasPackage => Package is not null;
    public string NoPackageText =>
        $"İndirilenler klasöründe bu kart için BIOS zip'i ({MsiBiosPackage.BoardIdFrom(_system) ?? "????"}v*.zip) bulunamadı. " +
        "MSI destek sayfasından indirin ya da dosyayı seçin.";

    private void Load(string path)
    {
        ZipPath = path;
        Package = MsiBiosPackage.Inspect(path, _system);
        Checks.Clear();
        foreach (var c in Package.Checks) Checks.Add(c);
        ReleaseNotes = Package.ReleaseNotes;
        IsDone = false;
        Steps.Clear();
        Status = null;
        OnPropertyChanged(nameof(HasPackage));
        OnSelectedDriveChanged(SelectedDrive);
    }

    partial void OnSelectedDriveChanged(UsbDrive? value)
    {
        DriveProblem = value is null ? null : MsiBiosPackage.ValidateDrive(value, Package?.ImageSize ?? 0);
        PrepareCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "MSI BIOS zip dosyasını seçin",
            Filter = "MSI BIOS (*.zip)|*.zip",
            InitialDirectory = MsiBiosPackage.DownloadsFolder() ?? "",
        };
        if (dialog.ShowDialog() == true) Load(dialog.FileName);
    }

    [RelayCommand]
    private void RefreshDrives()
    {
        Drives.Clear();
        foreach (var d in MsiBiosPackage.ListUsbDrives()) Drives.Add(d);
        SelectedDrive = Drives.FirstOrDefault(d => d.IsFat32) ?? Drives.FirstOrDefault();
        if (Drives.Count == 0) DriveProblem = "Takılı USB bellek yok. Bir bellek takıp \"Yenile\"ye basın.";
    }

    [RelayCommand]
    private void OpenSupport()
    {
        if (SupportUrl is not null) Process.Start(new ProcessStartInfo(SupportUrl) { UseShellExecute = true });
    }

    private bool CanPrepare() => Package?.CanPrepare == true && SelectedDrive is not null && DriveProblem is null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanPrepare))]
    private async Task PrepareAsync()
    {
        if (Package is null || SelectedDrive is null) return;
        var warnings = Package.Checks.Where(c => c.Level == BiosCheckLevel.Warning).ToList();
        var question = $"{Package.ImageEntry} dosyası {SelectedDrive.Root.TrimEnd('\\')} belleğine kopyalanacak. Bellekteki diğer dosyalar silinmez." +
                       (warnings.Count == 0 ? "" : "\n\nDikkat:\n" + string.Join("\n", warnings.Select(w => $"• {w.Title}: {w.Detail}"))) +
                       "\n\nDevam edilsin mi?";
        if (MessageBox.Show(question, "BIOS yardımcısı", MessageBoxButton.YesNo,
                warnings.Count == 0 ? MessageBoxImage.Question : MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        IsBusy = true;
        Status = "Kopyalanıyor ve doğrulanıyor...";
        try
        {
            var r = await MsiBiosPackage.CopyImageAsync(Package, SelectedDrive.Root);
            Status = r.Message;
            if (!r.Success) return;
            Steps.Clear();
            var steps = MsiBiosPackage.MFlashSteps(Package.ImageEntry!);
            for (var i = 0; i < steps.Count; i++) Steps.Add($"{i + 1}. {steps[i]}");
            // The update resets every BIOS setting: record what is in effect now so it can be compared afterwards.
            var version = Package.Version;
            var snapshot = await Task.Run(() => BiosSettings.CaptureAndSave(_system, $"BIOS {version} USB'ye hazırlandı"));
            SavedSettings = $"Güncellemeden önceki ayarlarınız kaydedildi: {BiosSettings.Describe(snapshot)}. " +
                            "Güncelleme bunları varsayılana döndürür; DriverPilot'un Sağlık sayfası güncellemeden sonra hangilerini yeniden ayarlamanız gerektiğini gösterir.";
            IsDone = true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
