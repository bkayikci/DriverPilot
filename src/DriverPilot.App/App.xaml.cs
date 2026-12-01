using System.Windows;
using System.Windows.Threading;
using DriverPilot.App.ViewModels;
using DriverPilot.Core.Util;
using Wpf.Ui.Appearance;

namespace DriverPilot.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Gözlemlenmeyen görev hatası", args.Exception);
            args.SetObserved();
        };
        Log.Info($"DriverPilot başlatıldı (yönetici: {Elevation.IsAdministrator})");

        // Weekly scheduled check: no window, at most a tray balloon.
        if (e.Args.Contains("--background-check", StringComparer.OrdinalIgnoreCase))
        {
            _ = BackgroundNotifier.RunAsync(this);
            return;
        }

        ApplicationThemeManager.ApplySystemTheme();
        var window = new MainWindow { DataContext = new MainViewModel() };
        MainWindow = window;
        window.Show();
        SystemThemeWatcher.Watch(window);

        // "--page cleanup" opens a page directly (used after "restart as administrator").
        var pageIndex = Array.IndexOf(e.Args, "--page");
        var shell = (MainViewModel)window.DataContext;
        if (pageIndex >= 0 && pageIndex + 1 < e.Args.Length)
            shell.Navigate(e.Args[pageIndex + 1]);

        // "--bios" opens the MSI BIOS helper (USB + M-Flash) directly.
        if (e.Args.Contains("--bios", StringComparer.OrdinalIgnoreCase))
        {
            window.ContentRendered += async (_, _) =>
            {
                var ctx = await AppState.Current.GetContextAsync();
                BiosWizard.Show(ctx.System, null);
            };
        }

        // "--scan" starts a driver scan right away (desktop shortcut / IT helpdesk use).
        if (e.Args.Contains("--scan", StringComparer.OrdinalIgnoreCase))
        {
            var drivers = shell.Navigate<DriversViewModel>();
            _ = drivers.ScanCommand.ExecuteAsync(null);
        }
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("İşlenmeyen arayüz hatası", e.Exception);
        MessageBox.Show($"Beklenmeyen bir hata oluştu:\n\n{e.Exception.Message}\n\nAyrıntılar günlük dosyasında: {Log.FilePath}",
            "DriverPilot", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
