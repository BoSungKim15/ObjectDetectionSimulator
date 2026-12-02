using System.Windows;
using System.Windows.Threading;
using ODS.Client.Services;
using ODS.Client.ViewModels;

namespace ODS.Client;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 조립(Composition Root): View → ViewModel → Service 의존 방향을 여기서만 연결
        var uiContext = SynchronizationContext.Current ?? new DispatcherSynchronizationContext(Dispatcher);
        var service = new DeviceConnectionService();
        var viewModel = new MainViewModel(service, uiContext);

        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();
    }
}
