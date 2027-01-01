using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RemoteConnect.Sessions;

namespace RemoteConnect;

/// <summary>Sesiones en su propia ventana.</summary>
public sealed partial class MainWindow
{
    private readonly List<SessionWindow> _detached = [];

    internal IEnumerable<SessionTab> AllSessions => _sessions.Concat(_detached.Select(w => w.Tab));

    /// <summary>Ventana sobre la que preguntar al usuario: la que está usando o su diálogo abierto.</summary>
    private Window DialogOwner
    {
        get
        {
            Window owner = IsLocked ? this : _detached.Find(HasFocus) ?? (Window)this;
            // Uno que se acaba de cerrar sigue un momento en la lista, y abrir algo sobre él falla.
            while (owner.OwnedWindows.LastOrDefault(w => w.IsVisible) is { } dialog)
                owner = dialog;
            return owner;

            static bool HasFocus(Window window) => window.IsActive || window.OwnedWindows.Any(HasFocus);
        }
    }

    private void OnDetach(object? sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is SessionTab tab)
            Detach(tab);
    }

    /// <summary>Lleva la sesión a otra ventana sin cortarla.</summary>
    internal SessionWindow Detach(SessionTab tab)
    {
        var window = new SessionWindow(tab);
        SetCommandsMenu(window.CommandsButton, () => tab);
        SetConsoleMenu(window.ConsoleButton, () => tab);
        window.ReturnRequested += () => Attach(window);
        window.UnlockRequested += BringToFront;
        window.Closing += (_, e) =>
        {
            if (!_closing && tab.EditedFiles.Count > 0 && e.CloseReason != WindowCloseReason.OSShutdown)
            {
                e.Cancel = true;
                Close(tab);
                return;
            }

            if (_detached.Remove(window))
                tab.Stop();
        };
        ShowOnFreeScreen(window);

        // El control nativo se destruye si se queda sin ventana al terminar este paso.
        SessionArea.Children.Remove(tab.View);
        window.Host.Children.Add(tab.View);
        (tab.View.IsVisible, tab.View.IsActive, tab.View.ShowsHeader) = (true, true, false);
        _detached.Add(window);
        RemoveTab(_sessions.IndexOf(tab));
        FocusLater(tab);
        return window;
    }

    internal void Attach(SessionWindow window)
    {
        var tab = window.Tab;
        window.Host.Children.Remove(tab.View);
        SessionArea.Children.Add(tab.View);
        _detached.Remove(window);
        _sessions.Add(tab);
        Tabs.SelectedItem = tab;
        UpdateSessionArea();
        window.Close();
        BringToFront();
        FocusLater(tab);
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>En otra pantalla si la hay, que es para lo que más se usa.</summary>
    private void ShowOnFreeScreen(SessionWindow window)
    {
        var current = Screens.ScreenFromWindow(this);
        var used = _detached.Select(w => w.Screens.ScreenFromWindow(w)).Append(current).ToList();
        var others = Screens.All.Where(s => !s.Equals(current)).ToList();
        if ((others.Find(s => !used.Contains(s)) ?? others.FirstOrDefault()) is { } screen)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = screen.WorkingArea.Position;
            window.Show();
            window.WindowState = WindowState.Maximized;
        }
        else
        {
            window.Show();
        }
    }

    /// <summary>Cuando el gestor de ventanas haya terminado de colocarla.</summary>
    private static void FocusLater(SessionTab tab) => DispatcherTimer.RunOnce(tab.Focus, TimeSpan.FromMilliseconds(400));
}
