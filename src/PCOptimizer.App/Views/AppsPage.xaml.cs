using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class AppsPage : Page
{
    public AppsViewModel ViewModel { get; } = new();

    public AppsPage()
    {
        InitializeComponent();
        ViewModel.Leftovers.CollectionChanged += (_, _) =>
            LeftoverPanel.Visibility = ViewModel.Leftovers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_, _) => await ViewModel.LoadAppsAsync();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await ViewModel.CheckUpdatesAsync();

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is UpdateRow row) await ViewModel.UpgradeAsync(row);
    }

    private async void UpdateAll_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.AgreementsAccepted)
        {
            await Ui.MessageAsync(XamlRoot, "Updates", "Tick the agreement box first. winget installs updates silently and accepts each package's licence on your behalf.");
            return;
        }
        await ViewModel.UpgradeAllAsync();
    }

    private async void LoadApps_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadAppsAsync();

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AppRow row) return;
        if (!await Ui.ConfirmAsync(XamlRoot, $"Uninstall {row.Name}?", "The app's own uninstaller will open. Afterwards PC Optimizer looks for leftover files and settings.", "Uninstall")) return;
        await ViewModel.UninstallAsync(row);
    }

    private async void RemoveLeftovers_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync(XamlRoot, "Remove leftovers?", "Folders go to the Recycle Bin. Registry keys are backed up first and can be restored from History.", "Remove")) return;
        await Ui.MessageAsync(XamlRoot, "Leftovers", ViewModel.RemoveLeftovers());
    }
}
