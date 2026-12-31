using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;

namespace RemoteConnect;

/// <summary>Pide la contraseña maestra antes de mostrar la ventana principal.</summary>
internal sealed class UnlockWindow : Window
{
    private readonly SecretVault _vault;

    public UnlockWindow(SecretVault vault)
    {
        _vault = vault;
        Title = "RemoteConnect";
        Width = 420;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var password = new TextBox { PasswordChar = '●' };
        var error = new TextBlock { Text = "La contraseña no es correcta.", Foreground = Brushes.IndianRed, IsVisible = false };
        var open = new Button { Content = "Abrir", IsDefault = true };
        open.Click += (_, _) =>
        {
            if (vault.Unlock(password.Text ?? ""))
            {
                Unlocked?.Invoke();
                return;
            }

            error.IsVisible = true;
            password.SelectAll();
            password.Focus();
        };
        var exit = new Button { Content = "Salir", IsCancel = true };
        exit.Click += (_, _) => Close();
        var forgotten = new Button { Content = "La he olvidado…" };
        forgotten.Click += async (_, _) => await ForgetAsync();

        Opened += (_, _) => password.Focus();
        DockPanel.SetDock(forgotten, Dock.Left);
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Contraseña maestra" },
                password,
                error,
                new DockPanel
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    Children =
                    {
                        forgotten,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                            Children = { open, exit },
                        },
                    },
                },
            },
        };
    }

    public event Action? Unlocked;

    private async Task ForgetAsync()
    {
        const string Question = "Sin la contraseña maestra no se pueden recuperar las contraseñas guardadas.\n\n"
            + "Puedes entrar borrándolas todas: se conservan las conexiones, las credenciales y sus usuarios, y tendrás que volver a "
            + "escribir las contraseñas.";
        if (!await MessageDialog.ConfirmAsync(this, Question, "Borrar las contraseñas"))
            return;
        try
        {
            _vault.Forget();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se han podido guardar los cambios en disco: {ex.Message}");
            return;
        }

        Unlocked?.Invoke();
    }
}
