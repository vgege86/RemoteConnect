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

    private const int MaxRecent = 5;

    private readonly ConnectionStore _store;
    private readonly SecretVault _vault;
    private readonly SessionServices _services;
    private readonly RecentConnections _recent;
    private readonly DispatcherTimer _notesTimer;
    private readonly DispatcherTimer _detailsTimer;
    private readonly string _settingsPath;
    private AppSettings _settings;

    /// <summary>Conexión cuyas notas se están mostrando, y su texto guardado.</summary>
    private (Guid Connection, string Saved)? _notes;
    private readonly ObservableCollection<SessionTab> _sessions = [];
    private readonly HashSet<Guid> _collapsed = [];
    private WindowState _stateBeforeFullScreen;
    private GridLength _sidebarWidth;
    private bool _closeConfirmed;

    /// <summary>Falso si en disco hay algo más antiguo que lo que se ve.</summary>
    private bool _isSaved = true;

    /// <summary>Ya se está cerrando todo, sin vuelta atrás.</summary>
    private bool _closing;

    public MainWindow(ConnectionStore store, SecretVault vault, HostKeyStore hostKeys, RecentConnections recent, string settingsPath)
    {
        _store = store;
        _vault = vault;
        _recent = recent;
        _settingsPath = settingsPath;
        _settings = AppSettings.Load(settingsPath);
        _services = new SessionServices(
            hostKeys, (title, label) => InputDialog.AskPasswordAsync(DialogOwner, title, label), GetPasswordAsync,
            connection => [.. store.GetTunnelPath(connection).Select(store.Resolve)])
        {
            Console = new ConsoleStyle(_settings.ConsoleFontSize, _settings.ConsoleColors),
            ReconnectConsoles = () => _settings.ReconnectConsoles,
            GetEditor = () => _settings.Editor,
        };
        _access = new AccessLog(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "access.jsonl"));
        _schedules = CreateScheduleRunner();
        _notesTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => SaveNotes());
        _notesTimer.Stop();
        var doubleTap = Avalonia.Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse) ?? TimeSpan.FromMilliseconds(500);
        _detailsTimer = new DispatcherTimer(doubleTap, DispatcherPriority.Background, (_, _) => ShowDetails());
        _detailsTimer.Stop();
        InitializeComponent();
        if (vault.IsPortable)
            Title += " (portable)";
        Opened += async (_, _) => await RequireMasterPasswordAsync();
        Tabs.ItemsSource = _sessions;
        RefreshTree();
        InitializeStatus();
        InitializeLock();
        InitializeCommands();
        InitializeConsole();
        InitializeSplit();
        InitializeSchedules();
        InitializeBackup();
        InitializeSync();
    }

    private static T Node<T>(object? sender) where T : class => (T)((Control)sender!).DataContext!;

    /// <summary>Avisa en la barra si hay una versión nueva; si no se puede saber, no dice nada.</summary>
    public async Task CheckForUpdatesAsync()
    {
        var current = typeof(MainWindow).Assembly.GetName().Version!;
        if (await UpdateChecker.GetNewerAsync(current) is not { } latest)
            return;
        UpdateButton.Content = $"Versión {latest} disponible";
        ToolTip.SetTip(UpdateButton, $"Tienes la {current.ToString(3)}. Abre la página de descarga.");
        UpdateButton.IsVisible = true;
    }

    private async void OnOpenUpdate(object? sender, RoutedEventArgs e)
    {
        if (!await Launcher.LaunchUriAsync(new Uri(UpdateChecker.LatestReleasePage)))
            await MessageDialog.ShowAsync(this, $"Descárgala de {UpdateChecker.LatestReleasePage}");
    }

    // ---- Árbol ----

    private void RefreshTree(Guid? select = null)
    {
        SaveNotes();
        RememberCollapsed();
        var selected = Tree.SelectedItem as ConnectionNode;
        select ??= selected?.Connection.Id;
        var filter = FilterBox.Text?.Trim() ?? "";

        var nodes = new List<GroupNode>();
        foreach (var category in _store.Categories.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var connections = category.Connections
                .Select(c => new ConnectionNode(c, category, category.Id))
                .Where(n => n.Matches(filter))
                .OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (filter.Length == 0 || connections.Count > 0)
                nodes.Add(new CategoryNode(category, connections, GetSharedList(category)?.Name));
        }

        // Al buscar sobran: sus conexiones ya salen en su categoría.
        if (filter.Length == 0)
            nodes.InsertRange(0, CreateShortcuts(nodes));
        foreach (var node in nodes)
        {
            node.IsExpanded = filter.Length > 0 || !_collapsed.Contains(node.Key);
            foreach (var connection in node.Connections)
                connection.Status = GetStatus(connection.Connection);
        }

        Tree.ItemsSource = nodes;
        // Una conexión puede estar en varios grupos: se prefiere el que tenía seleccionado y, si no, su categoría.
        var matches = nodes.SelectMany(n => n.Connections).Where(n => n.Connection.Id == select).ToList();
        Tree.SelectedItem = matches.Find(n => n.Group == selected?.Group) ?? matches.LastOrDefault();
        EmptyHint.Text = _store.Categories.Count == 0
            ? "Crea tu primera conexión o importa una colección."
            : "Haz doble clic en una conexión para abrirla.";
    }

    private List<GroupNode> CreateShortcuts(List<GroupNode> categories)
    {
        var all = categories.SelectMany(n => n.Connections).ToList();
        var favorites = all.FindAll(n => n.Connection.Favorite)
            .OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(n => new ConnectionNode(n.Connection, n.Category, GroupNode.Favorites)).ToList();
        var recent = _recent.Ids.Select(id => all.Find(n => n.Connection.Id == id)).OfType<ConnectionNode>()
            .Where(n => !n.Connection.Favorite).Take(MaxRecent)
            .Select(n => new ConnectionNode(n.Connection, n.Category, GroupNode.Recent)).ToList();

        var shortcuts = new List<GroupNode>();
        if (favorites.Count > 0)
            shortcuts.Add(new GroupNode(GroupNode.Favorites, "Favoritos", favorites));
        if (recent.Count > 0)
            shortcuts.Add(new GroupNode(GroupNode.Recent, "Recientes", recent));
        return shortcuts;
    }

    private void RememberCollapsed()
    {
        // Con un filtro activo todo se muestra desplegado: no refleja lo que eligió el usuario.
        if (Tree.ItemsSource is not List<GroupNode> nodes || nodes.OfType<CategoryNode>().Count() != _store.Categories.Count)
            return;
        foreach (var node in nodes)
        {
            if (node.IsExpanded)
                _collapsed.Remove(node.Key);
            else
                _collapsed.Add(node.Key);
        }
    }

    private void OnFilterChanged(object? sender, TextChangedEventArgs e) => RefreshTree();

    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        SaveNotes();
        // La ficha cambia el alto de la lista: si se mostrara ya, el segundo clic de un doble clic caería en otro sitio.
        _detailsTimer.Stop();
        _detailsTimer.Start();
    }

    private void ShowDetails()
    {
        _detailsTimer.Stop();
        SaveNotes();
        var connection = (Tree.SelectedItem as ConnectionNode)?.Connection;
        Details.IsVisible = connection is not null;
        _notes = connection is null ? null : (connection.Id, connection.Notes);
        NotesBox.Text = connection?.Notes;
        if (connection is null)
            return;
        DetailsName.Text = connection.Name;
        FilesButton.IsVisible = connection.Protocol == ConnectionProtocol.Ssh;
        ConnectButton.Content = connection.Protocol == ConnectionProtocol.Web ? "Abrir en el navegador" : "Conectar";
        CopyUserButton.IsVisible = CopyPasswordButton.IsVisible = connection.Protocol == ConnectionProtocol.Web;
        var tunnel = connection.TunnelId is { } id ? $"a través de «{_store.Find(id)?.Name ?? "?"}»"
            : connection.UsesGateway ? $"por la puerta de enlace «{connection.GatewayHost}»" : "";
        var account = connection.CredentialId is { } shared
            ? $"credencial «{_store.Credentials.Find(c => c.Id == shared)?.Name ?? "?"}»"
            : connection.UserName;
        DetailsAddress.Text = string.Join('\n', new[] { connection.Address, tunnel, account }.Where(line => line.Length > 0));
        DetailsDescription.Text = connection.Description;
    }

    private void OnNotesChanged(object? sender, TextChangedEventArgs e)
    {
        _notesTimer.Stop();
        _notesTimer.Start();
    }

    private void OnNotesLostFocus(object? sender, RoutedEventArgs e) => SaveNotes();

    /// <summary>Guarda las notas si han cambiado, sin rehacer el árbol: puede que se esté pulsando en él.</summary>
    private void SaveNotes()
    {
        _notesTimer.Stop();
        var text = NotesBox.Text ?? "";
        if (_notes is not var (id, saved) || text == saved)
            return;
        _notes = (id, text);
        if (_store.Categories.Find(c => c.Connections.Exists(p => p.Id == id)) is not { } category)
            return;
        var connection = _store.Find(id)! with { Notes = text };
        _store.Put(connection, category.Name);
        foreach (var node in ((IEnumerable<GroupNode>)Tree.ItemsSource!).SelectMany(g => g.Connections).Where(n => n.Connection.Id == id))
            node.Connection = connection;
        _ = SaveAsync();
    }

    private async void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is ConnectionNode node)
            await OpenAsync(node.Connection);
    }

    private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
            await CheckHostsAsync();
        if (e.Key != Key.Enter || Tree.SelectedItem is not ConnectionNode node)
            return;
        e.Handled = true;
        await OpenAsync(node.Connection);
    }

    // ---- Conexiones y categorías ----

    private async void OnNewConnection(object? sender, RoutedEventArgs e) =>
        await CreateAsync(Tree.SelectedItem switch
        {
            CategoryNode node => node.Name,
            ConnectionNode node => node.Category.Name,
            _ => _store.Categories.FirstOrDefault()?.Name ?? DefaultCategory,
        });

    private async void OnNewConnectionInCategory(object? sender, RoutedEventArgs e) =>
        await CreateAsync(Node<CategoryNode>(sender).Name);

    private Task CreateAsync(string category) =>
        EditAsync(new ConnectionProfile { CredentialId = _store.GetCommonCredential(category) }, category);

    private async void OnEditConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        await EditAsync(node.Connection, node.Category.Name);
    }

    private async void OnDuplicateConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        await EditAsync(node.Connection with { Id = Guid.NewGuid(), Name = node.Name + " (copia)", Favorite = false }, node.Category.Name);
    }

    private async Task<bool> EditAsync(ConnectionProfile connection, string category)
    {
        SaveNotes();
        connection = _store.Find(connection.Id) ?? connection;
        var dialog = new ConnectionDialog(connection, category, _store, _vault, EditCredentialAsync);
        if (await dialog.ShowDialog<ConnectionDialog.Result?>(DialogOwner) is not { } result)
            return false;
        _store.Put(result.Connection, result.Category);
        await SaveAsync();
        RefreshTree(result.Connection.Id);
        return true;
    }

    private async void OnToggleFavorite(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        _store.Put(node.Connection with { Favorite = !node.Connection.Favorite }, node.Category.Name);
        await SaveAsync();
        RefreshTree(node.Connection.Id);
    }

    private async void OnWake(object? sender, RoutedEventArgs e)
    {
        var connection = Node<ConnectionNode>(sender).Connection;
        string message;
        try
        {
            await WakeOnLan.SendAsync(WakeOnLan.ParseMac(connection.MacAddress)!);
            message = $"Se ha enviado la señal de encendido a «{connection.Name}». Puede tardar un par de minutos en arrancar.";
            if (connection.TunnelId is not null)
                message += "\n\nOjo: se conecta por un túnel, y la señal solo llega a los equipos de tu propia red.";
        }
        catch (IOException ex)
        {
            message = $"No se ha podido enviar la señal de encendido: {ex.Message}";
        }

        await MessageDialog.ShowAsync(this, message);
    }

    private async void OnDeleteConnection(object? sender, RoutedEventArgs e)
    {
        var node = Node<ConnectionNode>(sender);
        var question = $"¿Eliminar la conexión «{node.Name}»?";
        if (_store.GetTunnelUsers(node.Connection.Id).Select(c => c.Name).ToList() is { Count: > 0 } users)
            question += $"\n\nEstas conexiones la usan como túnel y dejarán de funcionar: {string.Join(", ", users)}.";
        if (!await MessageDialog.ConfirmAsync(this, question + DescribeSyncedDeletion(node.Category), "Eliminar"))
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
        if (!await MessageDialog.ConfirmAsync(this, question + DescribeSyncedDeletion(category), "Eliminar"))
            return;
        _store.Categories.Remove(category);
        await SaveAsync();
        RefreshTree();
    }

    private Task SaveAsync() => SaveAsync(sync: true);

    /// <param name="sync">Falso si los cambios son los que acaban de llegar de otro equipo.</param>
    private async Task SaveAsync(bool sync)
    {
        if (sync)
            ScheduleSync();
        try
        {
            _store.Save();
            _isSaved = true;
            ScheduleBackup();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _isSaved = false;
            await MessageDialog.ShowAsync(this, $"No se han podido guardar los cambios en disco: {ex.Message}");
        }
    }

    // ---- Credenciales compartidas ----

    private async void OnCredentials(object? sender, RoutedEventArgs e)
    {
        await PickCredentialAsync(null);
        RefreshTree();
    }

    private async void OnShareCredential(object? sender, RoutedEventArgs e)
    {
        var category = Node<CategoryNode>(sender).Category;
        // Las claves SSH tienen su propia contraseña y la de VNC no suele ser la de la cuenta.
        List<ConnectionProfile> Affected() =>
            [.. category.Connections.Where(c => c.Protocol is ConnectionProtocol.Rdp or ConnectionProtocol.Ssh && c.PrivateKeyPath.Length == 0)];
        if (Affected().Count == 0)
        {
            await MessageDialog.ShowAsync(this, $"«{category.Name}» no tiene conexiones RDP, ni SSH con contraseña.");
            return;
        }

        var picked = await PickCredentialAsync(
            $"Elige la credencial para las conexiones RDP y SSH de «{category.Name}» ({Affected().Count}). Sustituirá al usuario y la "
            + "contraseña que tengan ahora. Las VNC, las web y las que usan clave privada no cambian.");
        if (picked is not null)
        {
            foreach (var connection in Affected())
                _store.Put(connection with { CredentialId = picked.Id, UserName = "", ProtectedPassword = null }, category.Name);
            await SaveAsync();
        }

        RefreshTree();
    }

    private async void OnOptions(object? sender, RoutedEventArgs e)
    {
        var dialog = new OptionsDialog(_settings, _vault.HasMasterPassword, _store.Backup);
        if (await dialog.ShowDialog<OptionsDialog.Result?>(this) is not { } result)
            return;
        try
        {
            result.Settings.Save(_settingsPath);
            _settings = result.Settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se han podido guardar las opciones: {ex.Message}");
        }

        _ = CheckHostsAsync();
        await SetBackupAsync(result.Backup);
        if (result.ChangeMasterPassword)
            await ChangeMasterPasswordAsync();
    }

    /// <summary>En modo portable hay que ponerla antes de empezar.</summary>
    private async Task RequireMasterPasswordAsync()
    {
        while (_vault.NeedsMasterPassword)
        {
            if (await ChangeMasterPasswordAsync())
                continue;
            Close();
            return;
        }
    }

    /// <returns><c>false</c> si el usuario cancela.</returns>
    private async Task<bool> ChangeMasterPasswordAsync()
    {
        if (await new MasterPasswordDialog(_vault).ShowDialog<MasterPasswordDialog.Result?>(this) is not { } result)
            return false;
        try
        {
            var unreadable = _vault.SetMasterPassword(result.Password);
            var message = result.Password is null
                ? "Contraseña maestra quitada. Las contraseñas siguen guardadas y cifradas."
                : "Se pedirá la contraseña maestra al abrir RemoteConnect.";
            if (unreadable.Count > 0)
                message += $"\n\nEstas contraseñas ya no se podían descifrar; vuelve a escribirlas: {string.Join(", ", unreadable)}.";
            await MessageDialog.ShowAsync(this, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se ha podido cambiar la contraseña maestra, todo sigue como estaba: {ex.Message}");
        }

        LockButton.IsVisible = _vault.HasMasterPassword;
        // Las del árbol son las de antes, con las contraseñas cifradas de otra forma.
        RefreshTree();
        return true;
    }

    private Task<Credential?> PickCredentialAsync(string? message) =>
        new CredentialsDialog(_store, EditCredentialAsync, DeleteCredentialAsync, message).ShowDialog<Credential?>(this);

    private async Task<Credential?> EditCredentialAsync(Window owner, Credential credential)
    {
        var dialog = new CredentialDialog(credential, _vault, name => _store.FindCredential(name) is { } other && other.Id != credential.Id);
        if (await dialog.ShowDialog<Credential?>(owner) is not { } result)
            return null;
        _store.PutCredential(result);
        await SaveAsync();
        return result;
    }

    private async Task DeleteCredentialAsync(Window owner, Credential credential)
    {
        var users = _store.GetCredentialUsers(credential.Id).Select(c => c.Name).ToList();
        if (users.Count > 0)
        {
            await MessageDialog.ShowAsync(owner,
                $"No se puede eliminar «{credential.Name}» porque la usan: {string.Join(", ", users)}.\n\nElige antes otra credencial en ellas.");
            return;
        }

        if (!await MessageDialog.ConfirmAsync(owner, $"¿Eliminar la credencial «{credential.Name}»?", "Eliminar"))
            return;
        _store.Credentials.Remove(credential);
        await SaveAsync();
    }

    // ---- Importar y exportar ----

    private async void OnExportAll(object? sender, RoutedEventArgs e) => await ExportAsync(_store.Categories, "RemoteConnect", _store.Commands);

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

    private async Task ExportAsync(IReadOnlyCollection<Category> categories, string name, List<SavedCommand>? commands = null)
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
            var content = CollectionFile.Export(categories, _store.Credentials, _vault, options.Password, out var unreadable, commands);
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

    // ---- Sesiones ----

    private async void OnConnectSelected(object? sender, RoutedEventArgs e)
    {
        if (Tree.SelectedItem is ConnectionNode node)
            await OpenAsync(node.Connection);
    }

    private async void OnConnectNode(object? sender, RoutedEventArgs e) => await OpenAsync(Node<ConnectionNode>(sender).Connection);

    private async void OnOpenFiles(object? sender, RoutedEventArgs e) => await OpenAsync(Node<ConnectionNode>(sender).Connection, files: true);

    private async void OnOpenSelectedFiles(object? sender, RoutedEventArgs e)
    {
        if (Tree.SelectedItem is ConnectionNode node)
            await OpenAsync(node.Connection, files: true);
    }

    private async void OnOpenAnother(object? sender, RoutedEventArgs e) => await OpenAsync(Node<ConnectionNode>(sender).Connection, another: true);

    private async void OnConnectCategory(object? sender, RoutedEventArgs e)
    {
        var node = Node<CategoryNode>(sender);
        if (node.Connections.Count == 0
            || !await MessageDialog.ConfirmAsync(this, $"¿Abrir las conexiones de «{node.Name}» ({node.Connections.Count})?", "Conectar"))
            return;
        foreach (var connection in node.Connections)
        {
            // Si cancela una contraseña, no se le siguen pidiendo las demás.
            if (!await OpenAsync(connection.Connection))
                return;
        }
    }

    /// <param name="another">Abre otra pestaña aunque ya haya una.</param>
    /// <returns><c>false</c> si no se ha podido o el usuario ha cancelado.</returns>
    internal async Task<bool> OpenAsync(ConnectionProfile connection, bool files = false, bool another = false)
    {
        if (!another && AllSessions.FirstOrDefault(s => s.Connection.Id == connection.Id && s.ShowsFiles == files) is { } open)
        {
            if (_detached.Find(w => w.Tab == open) is { } window)
                window.Activate();
            else
                Tabs.SelectedItem = open;
            if (open.State == SessionState.Disconnected)
                await StartAsync(open);
            else
                open.Focus();
            return true;
        }

        if (OpensInBrowser(connection))
            return await OpenInBrowserAsync(connection);
        if (await PrepareAsync(connection) is not var (resolved, password, gateway))
            return false;
        var used = AllSessions.Where(s => s.Connection.Id == connection.Id && s.ShowsFiles == files).Select(s => s.Number).ToHashSet();
        var tab = new SessionTab(resolved, files, _services) { Number = Enumerable.Range(1, used.Count + 1).First(n => !used.Contains(n)) };
        tab.CloseRequested += Close;
        tab.ReconnectRequested += async t => await StartAsync(t);
        tab.EditRequested += async t =>
        {
            var category = _store.Categories.Find(c => c.Connections.Exists(p => p.Id == t.Connection.Id));
            if (category is not null && await EditAsync(Current(t), category.Name))
                await StartAsync(t);
        };

        tab.PropertyChanged += (_, _) => UpdateTabButtons();
        TrackAccess(tab);
        _recent.Add(connection.Id);
        RefreshTree();
        _sessions.Add(tab);
        SessionArea.Children.Add(tab.View);
        Tabs.SelectedItem = tab;
        tab.Start(resolved, password, gateway);
        UpdateSessionArea();
        return true;
    }

    private async Task StartAsync(SessionTab tab)
    {
        // Al editarla puede haber dejado de necesitar una pestaña.
        if (OpensInBrowser(Current(tab)))
        {
            Close(tab);
            await OpenInBrowserAsync(Current(tab));
            return;
        }

        if (await PrepareAsync(Current(tab)) is var (resolved, password, gateway))
            tab.Start(resolved, password, gateway);
    }

    /// <summary>Usuario y contraseña con los que conectar; <c>null</c> si faltan o se cancela.</summary>
    private async Task<(ConnectionProfile Connection, string? Password, GatewayAccount? Gateway)?> PrepareAsync(ConnectionProfile connection)
    {
        if (await ResolveAsync(connection) is not { } resolved)
            return null;
        connection = resolved;
        var (accepted, password) = await GetPasswordAsync(connection);
        if (!accepted)
            return null;
        if (!connection.UsesGateway)
            return (connection, password, null);
        if (connection.GatewayCredentialId is not { } id)
            return (connection, password, new GatewayAccount(connection.UserName, password ?? ""));
        if (_store.Credentials.Find(c => c.Id == id) is not { } credential)
        {
            await MessageDialog.ShowAsync(DialogOwner, $"La credencial de la puerta de enlace de «{connection.Name}» ya no existe. Edita la conexión y elige otra.");
            return null;
        }

        var secret = credential.ProtectedPassword is { } stored ? _vault.Unprotect(stored) : null;
        secret ??= await InputDialog.AskPasswordAsync(DialogOwner, connection.Name, $"Contraseña de {credential.UserName} en la puerta de enlace {connection.GatewayHost}");
        return secret is null ? null : (connection, password, new GatewayAccount(credential.UserName, secret));
    }

    /// <summary>La versión guardada, por si se ha editado con la pestaña abierta.</summary>
    private ConnectionProfile Current(SessionTab tab) =>
        _store.Find(tab.Connection.Id) ?? tab.Connection;

    private async Task<(bool Accepted, string? Password)> GetPasswordAsync(ConnectionProfile connection)
    {
        if (connection.ProtectedPassword is { } stored && _vault.Unprotect(stored) is { } saved)
            return (true, saved);
        // VNC, las web y las claves SSH pueden no tener contraseña: la sesión la pide solo si hace falta.
        if (connection.Protocol is ConnectionProtocol.Vnc or ConnectionProtocol.Web || connection.PrivateKeyPath.Length > 0)
            return (true, null);
        var password = await InputDialog.AskPasswordAsync(DialogOwner, connection.Name,
            connection.UserName.Length > 0 ? $"Contraseña de {connection.UserName}" : "Contraseña");
        return (password is not null, password);
    }

    private async void Close(SessionTab tab)
    {
        if (DescribeEdits([tab]) is { Length: > 0 } edits && !await MessageDialog.ConfirmAsync(DialogOwner, $"¿Cerrar «{tab.Title}»?\n\n{edits}", "Cerrar"))
            return;
        tab.Stop();
        _detached.Find(w => w.Tab == tab)?.Close();
        var index = _sessions.IndexOf(tab);
        if (index < 0)
            return;
        SessionArea.Children.Remove(tab.View);
        RemoveTab(index);
    }

    private static string DescribeEdits(IEnumerable<SessionTab> tabs)
    {
        var tabsWithEdits = tabs.Where(t => t.EditedFiles.Count > 0).ToList();
        if (tabsWithEdits.Count == 0)
            return "";
        var text = $"Estás editando {string.Join(", ", tabsWithEdits.SelectMany(t => t.EditedFiles))}. Lo que guardes después de cerrar ya no se subirá al servidor.";
        var unsent = tabsWithEdits.SelectMany(t => t.UnsentEdits).ToList();
        return unsent.Count == 0 ? text : $"{text}\n\nHay cambios sin subir, que se conservarán en este equipo:\n{string.Join('\n', unsent)}";
    }

    private void RemoveTab(int index)
    {
        var tab = _sessions[index];
        _sessions.RemoveAt(index);
        RemoveFromPanes(tab, index);
        if (_sessions.Count == 0 && _panes.Count > 1)
            Split(1, 1);
        else
            ArrangePanes();
        Tabs.SelectedItem = _panes[_activePane];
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
        if (selected is not null)
            ShowInPane(selected);
        UpdateTabButtons();
        // Después de que el control nativo vuelva a ser visible.
        Dispatcher.UIThread.Post(() => FocusSession(selected), DispatcherPriority.Background);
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
        SaveNotes();
        var active = AllSessions.Count(s => s.State != SessionState.Disconnected);
        if (!_closeConfirmed && active > 0 && e.CloseReason != WindowCloseReason.OSShutdown)
        {
            e.Cancel = true;
            if (!await MessageDialog.ConfirmAsync(this, $"Sesiones abiertas: {active}. ¿Desconectarlas y salir?\n\n{DescribeEdits(AllSessions)}".TrimEnd(), "Salir"))
                return;
            _closeConfirmed = true;
            Close();
            return;
        }

        if (!e.Cancel && SecretClipboard.IsPending && e.CloseReason != WindowCloseReason.OSShutdown)
        {
            e.Cancel = _closeConfirmed = true;
            await SecretClipboard.ClearAsync();
            Close();
            return;
        }

        if (!e.Cancel)
        {
            _closing = true;
            foreach (var window in _detached.ToList())
                window.Close();
            foreach (var session in _sessions)
                session.Stop();
            SyncBeforeClosing();
            BackUpBeforeClosing();
        }
    }
}
