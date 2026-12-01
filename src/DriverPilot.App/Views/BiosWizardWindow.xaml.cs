using DriverPilot.App.ViewModels;
using Wpf.Ui.Controls;

namespace DriverPilot.App.Views;

public partial class BiosWizardWindow : FluentWindow
{
    public BiosWizardWindow(BiosWizardViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
