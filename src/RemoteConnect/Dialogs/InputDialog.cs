using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace RemoteConnect.Dialogs;

/// <summary>Pide un texto o una contraseña.</summary>
internal sealed class InputDialog : Window
{
    private InputDialog(string title, string label, string initial, bool password, Func<string, string?>? validate)
    {
        Title = title;
        CanResize = false;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var input = new TextBox { Text = initial };
        if (password)
            input.PasswordChar = '●';
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var accept = new Button { Content = "Aceptar", IsDefault = true };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        accept.Click += (_, _) =>
        {
            var text = password ? input.Text ?? "" : input.Text?.Trim() ?? "";
            error.Text = validate?.Invoke(text);
            error.IsVisible = error.Text is not null;
            if (error.Text is null)
                Close(text);
        };
        cancel.Click += (_, _) => Close(null);
        Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                input,
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
    }

    /// <param name="validate">Devuelve el error que mostrar, o <c>null</c> si el texto es válido.</param>
    public static Task<string?> AskAsync(Window owner, string title, string label, string initial, Func<string, string?> validate) =>
        new InputDialog(title, label, initial, password: false, validate).ShowDialog<string?>(owner);

    public static Task<string?> AskPasswordAsync(Window owner, string title, string label, Func<string, string?>? validate = null) =>
        new InputDialog(title, label, "", password: true, validate).ShowDialog<string?>(owner);
}
