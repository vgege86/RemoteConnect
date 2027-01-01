using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;

namespace RemoteConnect.Sessions;

/// <summary>Página web a la que se llega por un túnel SSH: se ve en el navegador mientras la pestaña esté abierta.</summary>
internal sealed class WebSession : UserControl, IRemoteSession
{
    private readonly string _url;
    private bool _started;

    public WebSession(ConnectionProfile connection, string? password, Endpoint endpoint)
    {
        _url = connection.GetWebUrl(endpoint.Host, endpoint.Port);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        AddButton("Abrir en el navegador", OpenAsync);
        if (connection.UserName.Length > 0)
            AddButton("Copiar el usuario", () => TopLevel.GetTopLevel(this)!.Clipboard!.SetTextAsync(connection.UserName));
        if (!string.IsNullOrEmpty(password))
            AddButton("Copiar la contraseña", () => SecretClipboard.CopyAsync(TopLevel.GetTopLevel(this)!, password));
        Foreground = Brushes.White;
        Content = new StackPanel
        {
            MaxWidth = 560, Spacing = 16, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = connection.Name, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center },
                new SelectableTextBlock
                {
                    Text = $"El túnel está abierto: {connection.Address} se ve en el navegador como\n{_url}\n\nFuncionará mientras no cierres esta pestaña."
                        + (connection.WebSecure ? " El navegador puede avisar de que el certificado no es de esa dirección." : ""),
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                },
                buttons,
            },
        };

        void AddButton(string text, Func<Task> action)
        {
            var button = new Button { Content = text, Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(64, 64, 64)) };
            button.Click += async (_, _) => await action();
            buttons.Children.Add(button);
        }
    }

    public event Action? Connected;

    /// <summary>Del corte avisa el túnel.</summary>
    public event Action<SessionEnd>? Ended
    {
        add { }
        remove { }
    }

    public Control View => this;

    public void FocusRemote() => Focus();

    public void Disconnect()
    {
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_started)
            return;
        _started = true;
        // Cuando la pestaña haya terminado de prepararla.
        await Task.Yield();
        Connected?.Invoke();
        await OpenAsync();
    }

    private Task OpenAsync() => TopLevel.GetTopLevel(this) is { } window ? window.Launcher.LaunchUriAsync(new Uri(_url)) : Task.CompletedTask;
}
