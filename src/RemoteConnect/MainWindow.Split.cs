using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RemoteConnect.Platform;
using RemoteConnect.Sessions;

namespace RemoteConnect;

/// <summary>
/// Varias sesiones a la vista a la vez. Todas las vistas están siempre en la misma rejilla y solo cambian de celda: así las
/// nativas no se destruyen.
/// </summary>
public sealed partial class MainWindow
{
    private const double GapBetweenPanes = 4;

    /// <summary>Lo que se ve en cada parte; <c>null</c> si está vacía.</summary>
    private readonly List<SessionTab?> _panes = [null];

    /// <summary>Filas y columnas en las que se reparte la pantalla.</summary>
    private (int Rows, int Columns) _split = (1, 1);

    private int _activePane;
    private SessionTab? _lastNativeFocus;

    private void InitializeSplit()
    {
        SplitButton.Flyout = new MenuFlyout
        {
            Items = { Item("Una sesión", 1, 1), Item("Dos, una al lado de otra", 1, 2), Item("Dos, una encima de otra", 2, 1), Item("Cuatro", 2, 2) },
        };
        SessionArea.AddHandler(PointerPressedEvent, OnSessionAreaPressed, RoutingStrategies.Tunnel);
        // Los clics en una sesión nativa no pasan por Avalonia: se nota porque se queda con el teclado.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => FollowNativeFocus();
        Opened += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();

        MenuItem Item(string text, int rows, int columns)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => Split(rows, columns);
            return item;
        }
    }

    internal void Split(int rows, int columns)
    {
        var count = rows * columns;
        var active = _panes[_activePane];
        // La que se estaba usando se queda seguro; después, las que ya se veían y luego el resto.
        var shown = _panes.OfType<SessionTab>().ToList();
        if (active is not null && shown.IndexOf(active) >= count)
        {
            shown.Remove(active);
            shown.Insert(0, active);
        }

        shown = [.. shown.Union(_sessions).Take(count)];
        _panes.Clear();
        _panes.AddRange(shown);
        while (_panes.Count < count)
            _panes.Add(null);
        _split = (rows, columns);
        _activePane = Math.Max(0, _panes.IndexOf(active));

        SessionArea.ColumnDefinitions = new ColumnDefinitions(columns == 1 ? "*" : $"*,{GapBetweenPanes},*");
        SessionArea.RowDefinitions = new RowDefinitions(rows == 1 ? "*" : $"*,{GapBetweenPanes},*");
        ArrangePanes();
        FocusLater();
    }

    /// <summary>Pone en la parte activa la pestaña elegida, o activa la parte en la que ya se ve.</summary>
    private void ShowInPane(SessionTab tab)
    {
        if (_panes.IndexOf(tab) is >= 0 and var index)
        {
            _activePane = index;
        }
        else
        {
            // Antes un hueco que quitar una que se está viendo.
            if (_panes[_activePane] is not null && _panes.IndexOf(null) is >= 0 and var empty)
                _activePane = empty;
            _panes[_activePane] = tab;
        }

        ArrangePanes();
    }

    /// <summary>Sustituye una sesión que se cierra o se va a otra ventana por otra que no se vea.</summary>
    /// <param name="near">Posición que tenía entre las pestañas.</param>
    private void RemoveFromPanes(SessionTab tab, int near)
    {
        var pane = _panes.IndexOf(tab);
        if (pane < 0)
            return;
        _panes[pane] = _sessions.Skip(near).Concat(_sessions.Take(near).Reverse()).FirstOrDefault(s => !_panes.Contains(s));
        if (pane == _activePane && _panes[pane] is null && _panes.FindIndex(p => p is not null) is >= 0 and var other)
            _activePane = other;
    }

    private void ArrangePanes()
    {
        foreach (var extra in SessionArea.Children.Where(c => c is not SessionView).ToList())
            SessionArea.Children.Remove(extra);
        var divided = _panes.Count > 1;
        foreach (var session in _sessions)
        {
            var pane = _panes.IndexOf(session);
            session.View.ShowsHeader = divided;
            session.View.IsActive = pane == _activePane;
            session.View.IsVisible = pane >= 0;
            if (pane >= 0)
                Place(session.View, pane);
        }

        for (var i = 0; divided && i < _panes.Count; i++)
        {
            if (_panes[i] is not null)
                continue;
            var index = i;
            var empty = new Border
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(2),
                BorderBrush = i == _activePane ? Brushes.SteelBlue : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = "Vacía. Pulsa aquí y elige una pestaña o abre otra conexión.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            empty.PointerPressed += (_, _) =>
            {
                LocalSystem.TakeKeyboardFocus(this);
                _activePane = index;
                Tabs.SelectedItem = null;
                ArrangePanes();
            };
            Place(empty, i);
            SessionArea.Children.Add(empty);
        }

        if (_split.Columns > 1)
            AddSplitter(GridResizeDirection.Columns);
        if (_split.Rows > 1)
            AddSplitter(GridResizeDirection.Rows);

        void Place(Control control, int pane)
        {
            Grid.SetRow(control, pane / _split.Columns * 2);
            Grid.SetColumn(control, pane % _split.Columns * 2);
        }

        void AddSplitter(GridResizeDirection direction)
        {
            var splitter = new GridSplitter { ResizeDirection = direction };
            if (direction == GridResizeDirection.Columns)
            {
                Grid.SetColumn(splitter, 1);
                Grid.SetRowSpan(splitter, SessionArea.RowDefinitions.Count);
            }
            else
            {
                Grid.SetRow(splitter, 1);
                Grid.SetColumnSpan(splitter, SessionArea.ColumnDefinitions.Count);
            }

            SessionArea.Children.Add(splitter);
        }
    }

    private void OnSessionAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_panes.Count == 1 || (e.Source as Visual)?.FindAncestorOfType<SessionView>(includeSelf: true) is not { } view
            || _sessions.FirstOrDefault(s => s.View == view) is not { } tab)
            return;
        // El teclado puede tenerlo la ventana nativa de otra parte.
        if (!IsNative(tab))
            LocalSystem.TakeKeyboardFocus(this);
        Tabs.SelectedItem = tab;
        // Aunque ya fuera la elegida: se ha quitado el teclado a la ventana nativa.
        Dispatcher.UIThread.Post(() => FocusSession(tab), DispatcherPriority.Background);
    }

    /// <summary>Le da el teclado, salvo que ya lo tenga algo suyo, como un cuadro de búsqueda en el que se ha pulsado.</summary>
    private static void FocusSession(SessionTab? tab)
    {
        if (tab is not null && (!tab.View.IsKeyboardFocusWithin || IsNative(tab)))
            tab.Focus();
    }

    private static bool IsNative(SessionTab tab) => tab.View.GetVisualDescendants().OfType<NativeControlHost>().Any();

    /// <summary>
    /// Un escritorio remoto se queda con el teclado al pulsar en él, pero también por su cuenta al terminar de conectar. En el
    /// segundo caso se le quita, para que lo que se está escribiendo no vaya a parar a otro equipo.
    /// </summary>
    private void FollowNativeFocus()
    {
        var active = _panes[_activePane];
        var focused = _sessions.FirstOrDefault(s => s.HasNativeFocus);
        if (focused is not null && (focused != active || IsLocked))
        {
            // Solo al cambiar: al elegir otra pestaña, la anterior tarda un momento en soltar el teclado.
            if (focused != _lastNativeFocus && !IsLocked && _panes.Contains(focused) && focused.HasNativePointer)
            {
                Tabs.SelectedItem = focused;
            }
            else
            {
                LocalSystem.TakeKeyboardFocus(this);
                // Si ya lo ha soltado, que lo recupere después significa que se ha pulsado en él.
                if (!focused.HasNativeFocus)
                    focused = null;
                if (!IsLocked && active is not null && IsNative(active))
                    active.Focus();
            }
        }

        _lastNativeFocus = focused;
    }

    /// <summary>Cuando la rejilla haya terminado de colocarse.</summary>
    private void FocusLater() => DispatcherTimer.RunOnce(() => _panes[_activePane]?.Focus(), TimeSpan.FromMilliseconds(300));
}
