using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using RemoteConnect.Sessions;

namespace RemoteConnect;

/// <summary>Ventana con una sola sesión, sacada de las pestañas de la principal.</summary>
internal sealed class SessionWindow : Window
{
    private readonly DockPanel _content;
    private readonly StackPanel _locked;
    private WindowState _stateBeforeFullScreen;

    public SessionWindow(SessionTab tab)
    {
        Tab = tab;
        DataContext = tab;
        Width = 1100;
        Height = 750;
        MinWidth = 400;
        MinHeight = 300;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://RemoteConnect/Assets/icon.png")));
        Bind(TitleProperty, new ReflectionBinding(nameof(SessionTab.Title)));

        var state = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        state.Bind(Shape.FillProperty, new ReflectionBinding(nameof(SessionTab.StateBrush)));
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        title.Bind(TextBlock.TextProperty, new ReflectionBinding(nameof(SessionTab.Title)));
        foreach (var button in new[] { CommandsButton, ConsoleButton })
            button.Bind(IsVisibleProperty, new ReflectionBinding(nameof(SessionTab.AcceptsCommands)));

        var back = Flat("Volver a la ventana principal");
        back.Click += (_, _) => ReturnRequested?.Invoke();
        var fullScreen = Flat("Pantalla completa");
        fullScreen.Click += (_, _) =>
        {
            var enter = WindowState != WindowState.FullScreen;
            if (enter)
                _stateBeforeFullScreen = WindowState;
            WindowState = enter ? WindowState.FullScreen : _stateBeforeFullScreen;
            fullScreen.Content = enter ? "Salir de pantalla completa" : "Pantalla completa";
            Avalonia.Threading.DispatcherTimer.RunOnce(tab.Focus, TimeSpan.FromMilliseconds(400));
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { CommandsButton, ConsoleButton, back, fullScreen } };
        DockPanel.SetDock(buttons, Dock.Right);
        // La barra se queda también en pantalla completa: nada se puede dibujar encima de la sesión remota.
        var bar = new DockPanel
        {
            Children =
            {
                buttons,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0), Children = { state, title } },
            },
        };
        DockPanel.SetDock(bar, Dock.Top);
        _content = new DockPanel { Children = { bar, Host } };

        var unlock = new Button { Content = "Desbloquear…", HorizontalAlignment = HorizontalAlignment.Center };
        unlock.Click += (_, _) => UnlockRequested?.Invoke();
        _locked = new StackPanel
        {
            IsVisible = false, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { new TextBlock { Text = "RemoteConnect está bloqueado." }, unlock },
        };
        Content = new Panel { Children = { _content, _locked } };
    }

    public event Action? ReturnRequested;

    public event Action? UnlockRequested;

    public SessionTab Tab { get; }

    /// <summary>Donde va la vista de la sesión.</summary>
    public Panel Host { get; } = new();

    public Button CommandsButton { get; } = Flat("Comandos");

    public Button ConsoleButton { get; } = Flat("Consola");

    public bool IsLocked
    {
        get => _locked.IsVisible;
        set
        {
            _locked.IsVisible = value;
            _content.IsVisible = !value;
        }
    }

    private static Button Flat(string text) => new() { Content = text, Classes = { "flat" } };
}
