using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace RemoteConnect.Dialogs;

/// <summary>Mensaje con uno o varios botones; devuelve el índice del pulsado, o <c>null</c> si se cierra.</summary>
internal sealed class MessageDialog : Window
{
    private MessageDialog(string message, params string[] buttons)
    {
        Title = "RemoteConnect";
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i], IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            button.Click += (_, _) => Close(index);
            row.Children.Add(button);
        }

        // Sin un control con el foco, Intro y Escape no llegan a los botones.
        Opened += (_, _) => row.Children[0].Focus();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 20,
            MinWidth = 300,
            MaxWidth = 520,
            Children = { new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, row },
        };
    }

    public static Window Standalone(string message) =>
        new MessageDialog(message, "Cerrar") { WindowStartupLocation = WindowStartupLocation.CenterScreen };

    public static Task ShowAsync(Window owner, string message) => ChooseAsync(owner, message, "Aceptar");

    public static async Task<bool> ConfirmAsync(Window owner, string question, string action) =>
        await ChooseAsync(owner, question, action, "Cancelar") == 0;

    public static Task<int?> ChooseAsync(Window owner, string message, params string[] buttons) =>
        new MessageDialog(message, buttons).ShowDialog<int?>(owner);
}
