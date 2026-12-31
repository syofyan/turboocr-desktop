using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace TurboOcr.Desktop.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close(false);
        };
    }

    public ConfirmDialog(string title, string message, string confirmText, string cancelText) : this()
    {
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
    }

    void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);

    void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
