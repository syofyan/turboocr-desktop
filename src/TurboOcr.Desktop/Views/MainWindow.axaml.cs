using Avalonia.Controls;
using TurboOcr.Desktop.ViewModels;

namespace TurboOcr.Desktop.Views;

public partial class MainWindow : Window
{
    bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        if (DataContext is not MainViewModel vm) return;

        if (!vm.IsRunning)
        {
            vm.SaveSettings();
            return;
        }

        // Tahan penutupan sampai job membatalkan diri dan box di-terminate di finally.
        e.Cancel = true;
        _allowClose = true;
        try
        {
            await vm.ShutdownAsync(TimeSpan.FromSeconds(20));
        }
        catch
        {
            // Tetap tutup aplikasi; cleanup terbaik sudah diusahakan.
        }
        Close();
    }
}
