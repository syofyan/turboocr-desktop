namespace TurboOcr.Desktop.Application.Ports;

public interface IConfirmDialog
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText);
}
