using System.Windows;
using DepotTithe.App.Services;
using DepotTithe.App.ViewModels;
using DepotTithe.App.Views;

namespace DepotTithe.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        WindowsDepotTitheAppService service = new();
        MainWindow? window = null;
        WpfOperationConfirmationService confirmation = new(() => window);
        MainWindowViewModel viewModel = new(service, confirmation);

        window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();
    }
}
