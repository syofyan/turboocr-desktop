using Avalonia.Controls;
using TurboOcr.Desktop.ViewModels;

namespace TurboOcr.Desktop.Views;

public partial class MainWindow : Window
{
    readonly CloseCoordinator _closeCoordinator = new();

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (_closeCoordinator.HandleClosing(vm.IsRunning, out var startShutdown))
        {
            e.Cancel = true;
            if (!startShutdown) return;

            // Tahan penutupan (termasuk close berulang) sampai job membatalkan diri
            // dan box di-terminate di blok finally.
            try
            {
                await vm.ShutdownAsync(TimeSpan.FromSeconds(20));
            }
            catch
            {
                // Tetap tutup aplikasi; cleanup terbaik sudah diusahakan.
            }
            finally
            {
                _closeCoordinator.MarkShutdownComplete();
                Close();
            }
            return;
        }

        if (!vm.IsRunning)
            vm.SaveSettings();
    }
}
