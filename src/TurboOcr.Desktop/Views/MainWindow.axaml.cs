using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using TurboOcr.Desktop.ViewModels;

namespace TurboOcr.Desktop.Views;

public partial class MainWindow : Window
{
    readonly CloseCoordinator _closeCoordinator = new();

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;

        DragDrop.SetAllowDrop(InputDropZone, true);
        InputDropZone.AddHandler(DragDrop.DragEnterEvent, OnInputDragOver);
        InputDropZone.AddHandler(DragDrop.DragOverEvent, OnInputDragOver);
        InputDropZone.AddHandler(DragDrop.DragLeaveEvent, OnInputDragLeave);
        InputDropZone.AddHandler(DragDrop.DropEvent, OnInputDrop);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is IDisposable disposable)
            disposable.Dispose();
        base.OnClosed(e);
    }

    void OnInputDragOver(object? sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsRunning)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = DragDropEffects.Copy;
        if (DataContext is MainViewModel target)
            target.IsInputDragOver = true;
        e.Handled = true;
    }

    void OnInputDragLeave(object? sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsInputDragOver = false;
    }

    void OnInputDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsInputDragOver = false;
        if (DataContext is MainViewModel running && running.IsRunning)
        {
            e.Handled = true;
            return;
        }

        var files = e.DataTransfer.TryGetFiles();
        var paths = files?.Select(f => f.TryGetLocalPath());
        var folder = DropPathResolver.ResolveFolder(paths);
        if (folder is not null && DataContext is MainViewModel target)
            target.InputDirectory = folder;

        e.Handled = true;
    }

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (_closeCoordinator.HandleClosing(vm.IsRunning, out var startShutdown))
        {
            e.Cancel = true;
            if (!startShutdown) return;

            // Tahan penutupan (termasuk close berulang) sampai job membatalkan diri
            // dan box dihapus di blok finally.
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
