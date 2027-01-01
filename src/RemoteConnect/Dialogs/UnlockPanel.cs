using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <summary>Pide la contraseña maestra.</summary>
internal sealed class UnlockPanel : StackPanel
{
    private readonly TextBox _password = new() { PasswordChar = '●' };

    /// <param name="action">Texto del botón.</param>
    /// <param name="others">Otros botones, a continuación.</param>
    public UnlockPanel(SecretVault vault, string action, params Control[] others)
    {
        var error = new TextBlock { Text = "La contraseña no es correcta.", Foreground = Brushes.IndianRed, IsVisible = false };
        var open = new Button { Content = action, IsDefault = true };
        open.Click += (_, _) =>
        {
            if (vault.Unlock(_password.Text ?? ""))
            {
                Unlocked?.Invoke();
                return;
            }

            error.IsVisible = true;
            _password.SelectAll();
            _password.Focus();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0),
            Children = { open },
        };
        buttons.Children.AddRange(others);
        Spacing = 8;
        Children.AddRange([new TextBlock { Text = "Contraseña maestra" }, _password, error, buttons]);
    }

    public event Action? Unlocked;

    public void FocusPassword() => _password.Focus();
}
