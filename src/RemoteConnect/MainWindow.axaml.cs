using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Sessions;

namespace RemoteConnect;

public sealed partial class MainWindow : Window
{
    private const string DefaultCategory = "General";

    private static readonly FilePickerFileType CollectionType =
        new("Colección de RemoteConnect") { Patterns = ["*" + CollectionFile.Extension] };

    private readonly ConnectionStore _store;
    private readonly ISecretProtector _protector;
    private readonly SessionServices _services;
    private readonly ObservableCollection<SessionTab> _sessions = [];
    private readonly HashSet<Guid> _collapsed = [];
    private WindowState _stateBeforeFullScreen;
    private GridLength _sidebarWidth;
    private bool _closeConfirmed;

    public MainWindow(ConnectionStore store, ISecretProtector protector, HostKeyStore hostKeys)
    {
        _store = store;
        _protector = protector;
        _services = new SessionServices(
            hostKeys, (title, label) => InputDialog.AskPasswordAsync(this, title, label), GetPasswordAsync, store.GetTunnelPath);
        InitializeComponent();
        Tabs.ItemsSource = _sessions;
        RefreshTree();
    }

    private static T Node<T>(object? sender) where T : class => (T)((Control)sender!).DataContext!;

    // ---- Árbol ----

    private void RefreshTree(Guid? select = null)
    {
        RememberCollapsed();
        select ??= (Tree.SelectedItem as ConnectionNode)?.Connection.Id;
        var filter = FilterBox.Text?.Trim() ?? "";

        var nodes = new List<CategoryNode>();
        foreach (var category in _store.Categories.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var connections = category.Connections
                .Select(c => new ConnectionNode(c, category))
                .Where(n => n.Matches(filter))
                .OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (filter.Length == 0 || connections.Count > 0)
                nodes.Add(new CategoryNode(category, connections) { IsExpanded = filter.Length > 0 || !_collapsed.Contains(category.Id) });
        }

        Tree.ItemsSource = nodes;
        Tree.SelectedItem = nodes.SelectMany(n => n.Connections).FirstOrDefault(n => n.Connection.Id == select);
        EmptyHint.Text = _store.Categories.Count == 0
            ? "Crea tu primera conexión o importa una colección."
            : "Haz doble clic en una conexión para abrirla.";
    }

    private void RememberCollapsed()
    {
        // Con un filtro activo todo se muestra desplegado: no refleja lo que eligió el usuario.
        if (Tree.ItemsSource is not List<CategoryNode> nodes || nodes.Count != _store.Categories.Count)
            return;
        foreach (var node in nodes)
        {
            if (node.IsExpanded)
                _collapsed.Remove(node.Category.Id);
            else
                _collapsed.Add(node.Category.Id);
        }
    }

    private void OnFilterChanged(object? sender, TextChangedEventArgs e) => RefreshTree();

    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var connection = (Tree.SelectedItem as ConnectionNode)?.Connection;
        Details.IsVisible = connection is not null;
        if (connection is null)
            return;
        DetailsName.Text = connection.Name;
        var tunnel = connection.TunnelId is { } id ? $"a través de «{_store.Find(id)?.Name ?? "?"}»" : "";
        DetailsAddress.Text = string.Join('\n', new[] { connection.Address, tunnel, connection.UserName }.Where(line => line.Length > 0));
        DetailsDescription.Text = connection.Description;
    }

    private async void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is ConnectionNode node)
            await OpenAsync(node.Connection);
    }

    private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Tree.SelectedItem is not ConnectionNode node)
            return;
        e.Handled = true;
        await OpenAsync(node.Connection);
    }

    // ---- Conexiones y categorías ----

    private async void OnNewConnection(object? sender, RoutedEventArgs e) =>
        await EditAsync(new ConnectionProfile(), Tree.SelectedItem switch
        {
            CategoryNode node => node.Name,
            ConnectionNode node => node.Category.Name,
            _ => _store.Categories.FirstOrDefault()?.Name ?? DefaultCategory,
        });

    private async void OnNewConnectionInCategory(object? sender, RoutedEventArgs e) =>
        await EditAsync(new ConnectionProfile(), Node<CategoryNode>(sender).Name);

    private async void OnEditConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        await EditAsync(node.Connection, node.Category.Name);
    }

    private async void OnDuplicateConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        await EditAsync(node.Connection with { Id = Guid.NewGuid(), Name = node.Name + " (copia)" }, node.Category.Name);
    }

    private async Task<bool> EditAsync(ConnectionProfile connection, string category)
    {
        var dialog = new ConnectionDialog(connection, category, _store.Categories.Select(c => c.Name), _protector,
            _store.GetPossibleTunnels(connection));
        if (await dialog.ShowDialog<ConnectionDialog.Result?>(this) is not { } result)
            return false;
        _store.Put(result.Connection, result.Category);
        await SaveAsync();
        RefreshTree(result.Connection.Id);
        return true;
    }

    private async void OnDeleteConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        var question = $"¿Eliminar la conexión «{node.Name}»?";
        if (_store.GetTunnelUsers(node.Connection.Id).Select(c => c.Name).ToList() is { Count: > 0 } users)
            question += $"\n\nEstas conexiones la usan como túnel y dejarán de funcionar: {string.Join(", ", users)}.";
        if (!await MessageDialog.ConfirmAsync(this, question, "Eliminar"))
            return;
        _store.Remove(node.Connection.Id);
        await SaveAsync();
        RefreshTree();
    }

    private async void OnNewCategory(object? sender, RoutedEventArgs e)
    {
        if (await AskCategoryNameAsync("Nueva categoría", "", null) is not { } name)
            return;
        _store.GetOrAddCategory(name);
        await SaveAsync();
        RefreshTree();
    }

    private async void OnRenameCategory(object? sender, RoutedEventArgs e)
    {
        var category = Node<CategoryNode>(sender).Category;
        if (await AskCategoryNameAsync("Cambiar nombre", category.Name, category) is not { } name)
            return;
        category.Name = name;
        await SaveAsync();
        RefreshTree();
    }

    private Task<string?> AskCategoryNameAsync(string title, string initial, Category? current) =>
        InputDialog.AskAsync(this, title, "Nombre de la categoría o cliente", initial, text =>
            text.Length == 0 ? "El nombre es obligatorio."
            : _store.FindCategory(text) is { } other && other != current ? "Ya existe una categoría con ese nombre."
            : null);

    private async void OnDeleteCategory(object? sender, RoutedEventArgs e)
    {
        var category = Node<CategoryNode>(sender).Category;
        var count = category.Connections.Count;
        var question = count == 0
            ? $"¿Eliminar la categoría «{category.Name}»?"
            : $"¿Eliminar la categoría «{category.Name}» y sus conexiones ({count})?";
        if (!await MessageDialog.ConfirmAsync(this, question, "Eliminar"))
            return;
        _store.Categories.Remove(category);
        await SaveAsync();
        RefreshTree();
    }

    private async Task SaveAsync()
    {
        try
        {
            _store.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se han podido guardar los cambios en disco: {ex.Message}");
        }
    }

    // ---- Importar y exportar ----

    private async void OnExportAll(object? sender, RoutedEventArgs e) => await ExportAsync(_store.Categories, "RemoteConnect");

    private async void OnExportCategory(object? sender, RoutedEventArgs e)
    {
        var category = Node<CategoryNode>(sender).Category;
        await ExportAsync([category], category.Name);
    }

    private async void OnExportConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        List<Category> categories = [new Category { Name = node.Category.Name, Connections = [node.Connection] }];
        if (node.Connection.TunnelId is not null && await AddTunnelsAsync(node.Connection, categories) is false)
            return;
        await ExportAsync(categories, node.Name);
    }

    /// <returns><c>false</c> si el usuario cancela.</returns>
    private async Task<bool> AddTunnelsAsync(ConnectionProfile connection, List<Category> categories)
    {
        IReadOnlyList<ConnectionProfile> tunnels;
        try
        {
            tunnels = _store.GetTunnelPath(connection);
        }
        catch (InvalidDataException)
        {
            // El túnel ya no existe: se exporta solo la conexión.
            return true;
        }

        var choice = await MessageDialog.ChooseAsync(this,
            $"Esta conexión pasa por el túnel SSH de: {string.Join(", ", tunnels.Select(t => t.Name))}. Sin él no funcionará en otro equipo. "
            + "Si pones contraseña al fichero, también se incluirán sus credenciales.",
            "Incluir el túnel", "Solo la conexión", "Cancelar");
        if (choice is not (0 or 1))
            return false;
        if (choice == 0)
        {
            foreach (var tunnel in tunnels)
            {
                var name = _store.Categories.Find(c => c.Connections.Contains(tunnel))!.Name;
                var category = categories.Find(c => c.Name == name);
                if (category is null)
                    categories.Add(category = new Category { Name = name });
                category.Connections.Add(tunnel);
            }
        }

        return true;
    }

    private async Task ExportAsync(IReadOnlyCollection<Category> categories, string name)
    {
        if (categories.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "No hay conexiones que exportar.");
            return;
        }

        if (await new ExportDialog().ShowDialog<ExportDialog.Result?>(this) is not { } options)
            return;

        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar conexiones",
            SuggestedFileName = string.Join("_", name.Split(Path.GetInvalidFileNameChars())),
            DefaultExtension = CollectionFile.Extension.TrimStart('.'),
            FileTypeChoices = [CollectionType],
        });
        if (file is null)
            return;

        try
        {
            var content = CollectionFile.Export(categories, _protector, options.Password, out var unreadable);
            await using (var stream = await file.OpenWriteAsync())
            {
                stream.SetLength(0);
                await stream.WriteAsync(content);
            }

            if (unreadable.Count > 0)
            {
                await MessageDialog.ShowAsync(this,
                    "Exportado, pero sin estas contraseñas, que no se han podido descifrar:\n\n" + string.Join("\n", unreadable));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se ha podido exportar: {ex.Message}");
        }
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar conexiones", FileTypeFilter = [CollectionType, FilePickerFileTypes.All],
        });
        if (files.Count == 0)
            return;

        try
        {
            using var content = new MemoryStream();
            await using (var stream = await files[0].OpenReadAsync())
                await stream.CopyToAsync(content);

            if (await ReadCollectionAsync(content.ToArray()) is not { } categories)
                return;

            var action = DuplicateAction.KeepBoth;
            var duplicates = CollectionImporter.CountDuplicates(_store, categories);
            if (duplicates > 0)
            {
                var choice = await MessageDialog.ChooseAsync(this,
                    $"Conexiones que ya existen con el mismo nombre y categoría: {duplicates}. ¿Qué quieres hacer con ellas?",
                    "Reemplazar", "Conservar ambas", "Omitir", "Cancelar");
                if (choice is not (0 or 1 or 2))
                    return;
                action = choice switch { 0 => DuplicateAction.Replace, 1 => DuplicateAction.KeepBoth, _ => DuplicateAction.Skip };
            }

            var result = CollectionImporter.Merge(_store, categories, _protector, action);
            await SaveAsync();
            RefreshTree();
            await MessageDialog.ShowAsync(this,
                $"Importación terminada.\n\nNuevas: {result.Added}\nReemplazadas: {result.Replaced}\nOmitidas: {result.Skipped}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await MessageDialog.ShowAsync(this, $"No se ha podido importar: {ex.Message}");
        }
    }

    private async Task<List<ExportedCategory>?> ReadCollectionAsync(byte[] content)
    {
        if (!CollectionFile.IsEncrypted(content))
            return CollectionFile.Import(content, null);

        List<ExportedCategory>? categories = null;
        await InputDialog.AskPasswordAsync(this, "Colección protegida", "Contraseña de la colección", text =>
        {
            try
            {
                categories = CollectionFile.Import(content, text);
                return null;
            }
            catch (CollectionPasswordException ex)
            {
                return ex.Message;
            }
        });
        return categories;
    }

    // ---- Sesiones ----

    private async void OnConnectSelected(object? sender, RoutedEventArgs e)
    {
        if (Tree.SelectedItem is ConnectionNode node)
            await OpenAsync(node.Connection);
    }

    private async void OnConnectNode(object? sender, RoutedEventArgs e) => await OpenAsync(Node<ConnectionNode>(sender).Connection);

    private async Task OpenAsync(ConnectionProfile connection)
    {
        if (_sessions.FirstOrDefault(s => s.Connection.Id == connection.Id) is { } open)
        {
            Tabs.SelectedItem = open;
            if (open.State == SessionState.Disconnected)
                await StartAsync(open);
            else
                open.Focus();
            return;
        }

        var tab = new SessionTab(connection, _services);
        tab.CloseRequested += Close;
        tab.ReconnectRequested += async t => await StartAsync(t);
        tab.EditRequested += async t =>
        {
            var category = _store.Categories.Find(c => c.Connections.Exists(p => p.Id == t.Connection.Id));
            if (category is not null && await EditAsync(Current(t), category.Name))
                await StartAsync(t);
        };

        var (accepted, password) = await GetPasswordAsync(connection);
        if (!accepted)
            return;
        _sessions.Add(tab);
        SessionArea.Children.Add(tab.View);
        Tabs.SelectedItem = tab;
        tab.Start(connection, password);
        UpdateSessionArea();
    }

    private async Task StartAsync(SessionTab tab)
    {
        var connection = Current(tab);
        var (accepted, password) = await GetPasswordAsync(connection);
        if (accepted)
            tab.Start(connection, password);
    }

    /// <summary>La versión guardada, por si se ha editado con la pestaña abierta.</summary>
    private ConnectionProfile Current(SessionTab tab) =>
        _store.Find(tab.Connection.Id) ?? tab.Connection;

    private async Task<(bool Accepted, string? Password)> GetPasswordAsync(ConnectionProfile connection)
    {
        if (connection.ProtectedPassword is { } stored && _protector.Unprotect(stored) is { } saved)
            return (true, saved);
        // VNC y las claves SSH pueden no tener contraseña: la sesión la pide solo si hace falta.
        if (connection.Protocol == ConnectionProtocol.Vnc || connection.PrivateKeyPath.Length > 0)
            return (true, null);
        var password = await InputDialog.AskPasswordAsync(this, connection.Name,
            connection.UserName.Length > 0 ? $"Contraseña de {connection.UserName}" : "Contraseña");
        return (password is not null, password);
    }

    private void Close(SessionTab tab)
    {
        var index = _sessions.IndexOf(tab);
        if (index < 0)
            return;
        tab.Stop();
        SessionArea.Children.Remove(tab.View);
        _sessions.RemoveAt(index);
        if (Tabs.SelectedItem is null && _sessions.Count > 0)
            Tabs.SelectedIndex = Math.Min(index, _sessions.Count - 1);
        UpdateSessionArea();
    }

    private void UpdateSessionArea()
    {
        TabBar.IsVisible = _sessions.Count > 0;
        EmptyHint.IsVisible = _sessions.Count == 0;
        if (_sessions.Count == 0 && WindowState == WindowState.FullScreen)
            ToggleFullScreen();
    }

    private void OnTabSelected(object? sender, SelectionChangedEventArgs e)
    {
        var selected = Tabs.SelectedItem as SessionTab;
        foreach (var session in _sessions)
            session.View.IsVisible = session == selected;
        // Después de que el control nativo vuelva a ser visible.
        Dispatcher.UIThread.Post(() => selected?.Focus(), DispatcherPriority.Background);
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
            Close(Node<SessionTab>(sender));
    }

    private void OnCloseTab(object? sender, RoutedEventArgs e) => Close(Node<SessionTab>(sender));

    private void OnToggleFullScreen(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        var columns = ((Grid)Sidebar.Parent!).ColumnDefinitions;
        var enter = WindowState != WindowState.FullScreen;
        if (enter)
        {
            _stateBeforeFullScreen = WindowState;
            _sidebarWidth = columns[0].Width;
        }

        // La barra de pestañas se queda: nada de la aplicación se puede dibujar encima de la sesión remota.
        Toolbar.IsVisible = Sidebar.IsVisible = Splitter.IsVisible = !enter;
        columns[0].Width = enter ? new GridLength(0) : _sidebarWidth;
        columns[1].Width = new GridLength(enter ? 0 : 4);
        FullScreenButton.Content = enter ? "Salir de pantalla completa" : "Pantalla completa";
        WindowState = enter ? WindowState.FullScreen : _stateBeforeFullScreen;
        // El gestor de ventanas recoloca el foco al cambiar de estado: se le devuelve a la sesión después.
        DispatcherTimer.RunOnce(() => (Tabs.SelectedItem as SessionTab)?.Focus(), TimeSpan.FromMilliseconds(400));
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        var active = _sessions.Count(s => s.State != SessionState.Disconnected);
        if (!_closeConfirmed && active > 0 && e.CloseReason != WindowCloseReason.OSShutdown)
        {
            e.Cancel = true;
            if (!await MessageDialog.ConfirmAsync(this, $"Sesiones abiertas: {active}. ¿Desconectarlas y salir?", "Salir"))
                return;
            _closeConfirmed = true;
            Close();
            return;
        }

        if (!e.Cancel)
        {
            foreach (var session in _sessions)
                session.Stop();
        }
    }
}
