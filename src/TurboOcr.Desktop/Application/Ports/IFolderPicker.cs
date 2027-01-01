namespace TurboOcr.Desktop.Application.Ports;

public interface IFolderPicker
{
    Task<string?> PickFolderAsync(string title, string? initialDirectory = null);
}
