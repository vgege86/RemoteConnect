using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RemoteConnect.Dialogs;

public sealed partial class ExportDialog : Window
{
    private const int MinPasswordLength = 8;

    public ExportDialog() => InitializeComponent();

    /// <param name="Password"><c>null</c> para exportar sin contraseñas.</param>
    public sealed record Result(string? Password);

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        if (Include.IsChecked != true)
        {
            Close(new Result(null));
            return;
        }

        var password = Password.Text ?? "";
        Error.Text = password.Length < MinPasswordLength ? $"Usa al menos {MinPasswordLength} caracteres."
            : password != Repeat.Text ? "Las contraseñas no coinciden."
            : null;
        Error.IsVisible = Error.Text is not null;
        if (Error.Text is null)
            Close(new Result(password));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
