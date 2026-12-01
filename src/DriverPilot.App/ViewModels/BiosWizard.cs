using System.Globalization;
using System.Windows;
using DriverPilot.App.Views;
using DriverPilot.Core.Models;
using DriverPilot.Core.Providers.Vendors;

namespace DriverPilot.App.ViewModels;

public static class BiosWizard
{
    /// <summary>Opens the MSI BIOS helper as a modal window over the main window.</summary>
    public static void Show(SystemInfo system, string? supportUrl)
    {
        supportUrl ??= system.BaseBoardProduct is { Length: > 0 } product
            ? string.Format(CultureInfo.InvariantCulture, MotherboardProvider.MsiSupportPage, MotherboardProvider.MsiSlug(product))
            : null;
        var window = new BiosWizardWindow(new BiosWizardViewModel(system, supportUrl)) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
    }
}
