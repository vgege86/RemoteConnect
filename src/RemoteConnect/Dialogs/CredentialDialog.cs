using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <summary>Crea o edita una credencial compartida.</summary>
internal sealed class CredentialDialog : Window
{
    /// <param name="isNameTaken">Si otra credencial ya usa el nombre.</param>
    public CredentialDialog(Credential credential, ISecretProtector protector, Predicate<string> isNameTaken)
    {
        Title = "Credencial";
        Width = 440;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var originalPassword = credential.ProtectedPassword is { } stored ? protector.Unprotect(stored) ?? "" : "";
        var name = new TextBox { Text = credential.Name, PlaceholderText = "Cliente 1 - administrador" };
        var user = new TextBox { Text = credential.UserName, PlaceholderText = @"usuario o DOMINIO\usuario; en VNC no se usa" };
        var password = new TextBox { Text = originalPassword, PasswordChar = '●', PlaceholderText = "Vacía: se pedirá al conectar" };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        var accept = new Button { Content = "Guardar", IsDefault = true };
        accept.Click += (_, _) =>
        {
            var text = password.Text ?? "";
            var result = credential with
            {
                Name = name.Text?.Trim() ?? "",
                UserName = user.Text?.Trim() ?? "",
                // Sin cambios se conserva lo guardado, incluso si aquí no se ha podido descifrar.
                ProtectedPassword = text == originalPassword ? credential.ProtectedPassword
                    : text.Length == 0 ? null
                    : protector.Protect(text),
            };
            error.Text = result.Validate() ?? (isNameTaken(result.Name) ? "Ya existe una credencial con ese nombre." : null);
            error.IsVisible = error.Text is not null;
            if (error.Text is null)
                Close(result);
        };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        Opened += (_, _) => name.Focus();
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Nombre" }, name,
                new TextBlock { Text = "Usuario" }, user,
                new TextBlock { Text = "Contraseña" }, password,
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
    }
}
