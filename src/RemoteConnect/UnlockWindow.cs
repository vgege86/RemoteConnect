using Avalonia;
using Avalonia.Controls;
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

        var forgotten = new Button { Content = "La he olvidado…" };
        forgotten.Click += async (_, _) => await ForgetAsync();
        var exit = new Button { Content = "Salir", IsCancel = true };
        exit.Click += (_, _) => Close();
        var panel = new UnlockPanel(vault, "Abrir", forgotten, exit) { Margin = new Thickness(20) };
        panel.Unlocked += () => Unlocked?.Invoke();
        Opened += (_, _) => panel.FocusPassword();
        Content = panel;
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
