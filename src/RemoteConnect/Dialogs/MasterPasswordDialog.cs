using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <summary>Pone, cambia o quita la contraseña maestra, después de comprobar la actual.</summary>
internal sealed class MasterPasswordDialog : Window
{
    private const int MinLength = 8;

    private readonly SecretVault _vault;
    private readonly TextBox _current = new() { PasswordChar = '●' };
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _repeat = new() { PasswordChar = '●' };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    public MasterPasswordDialog(SecretVault vault)
    {
        _vault = vault;
        Title = "Contraseña maestra";
        Width = 460;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var accept = new Button { Content = "Guardar", IsDefault = true };
        accept.Click += (_, _) => Accept(remove: false);
        var remove = new Button { Content = "Quitarla", IsVisible = vault.HasMasterPassword && !vault.IsPortable };
        remove.Click += (_, _) => Accept(remove: true);
        var cancel = new Button { Content = vault.NeedsMasterPassword ? "Salir" : "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock
                {
                    Text = (vault.NeedsMasterPassword
                            ? "En modo portable tus conexiones se guardan junto al programa. Elige una contraseña maestra para que "
                                + "nadie pueda leer las contraseñas si pierdes el USB.\n\n"
                            : "")
                        + "Se pedirá al abrir RemoteConnect y protege las contraseñas guardadas aunque alguien copie tus ficheros. "
                        + "Si la olvidas no se puede recuperar: habría que borrar las contraseñas guardadas.",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
                },
            },
        };
        if (vault.HasMasterPassword)
            panel.Children.AddRange([new TextBlock { Text = "Contraseña actual" }, _current]);
        panel.Children.AddRange(
        [
            new TextBlock { Text = "Contraseña nueva" }, _password,
            new TextBlock { Text = "Repetir la nueva" }, _repeat,
            _error,
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, remove, cancel },
            },
        ]);
        Content = panel;
        Opened += (_, _) => (vault.HasMasterPassword ? _current : _password).Focus();
    }

    /// <param name="Password"><c>null</c> para quitarla.</param>
    public sealed record Result(string? Password);

    private void Accept(bool remove)
    {
        var password = _password.Text ?? "";
        _error.Text = !remove && password.Length < MinLength ? $"Usa al menos {MinLength} caracteres."
            : !remove && password != (_repeat.Text ?? "") ? "Las contraseñas nuevas no coinciden."
            : !_vault.Unlock(_current.Text ?? "") ? "La contraseña actual no es correcta."
            : null;
        _error.IsVisible = _error.Text is not null;
        if (_error.Text is null)
            Close(new Result(remove ? null : password));
    }
}
