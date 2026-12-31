using Avalonia.Controls.ApplicationLifetimes;
using TurboOcr.Desktop.Application.Ports;

namespace TurboOcr.Desktop.Views;

public sealed class AvaloniaConfirmDialog : IConfirmDialog
{
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow is not { } owner)
        {
            return false;
        }

        var dialog = new ConfirmDialog(title, message, confirmText, cancelText);
        return await dialog.ShowDialog<bool>(owner);
    }
}
