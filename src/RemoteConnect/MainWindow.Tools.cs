using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Platform;
using RemoteConnect.Sessions;

namespace RemoteConnect;

/// <summary>Conexiones web, menú de la consola, registro de accesos y comandos programados.</summary>
public sealed partial class MainWindow
{
    private static readonly FilePickerFileType TextType = new("Texto") { Patterns = ["*.txt", "*.log"] };

    private readonly AccessLog _access;
    private readonly ScheduleRunner _schedules;
    private readonly List<string> _newFailures = [];

    // ---- Web ----

    private static bool OpensInBrowser(ConnectionProfile connection) => connection is { Protocol: ConnectionProtocol.Web, TunnelId: null };

    private async Task<bool> OpenInBrowserAsync(ConnectionProfile connection)
    {
        if (!await Launcher.LaunchUriAsync(new Uri(connection.Address)))
        {
            await MessageDialog.ShowAsync(DialogOwner, $"No se ha podido abrir el navegador. La dirección es:\n\n{connection.Address}");
            return false;
        }

        if (_settings.LogAccess)
        {
            // No se puede saber cuándo se cierra la página.
            var now = DateTimeOffset.Now;
            _access.End(_access.Start(CategoryOf(connection), connection.Name, "WEB", connection.Address, now), now);
        }

        _recent.Add(connection.Id);
        RefreshTree();
        return true;
    }

    private string CategoryOf(ConnectionProfile connection) =>
        _store.Categories.Find(c => c.Connections.Exists(p => p.Id == connection.Id))?.Name ?? "";

    private async void OnCopyUser(object? sender, RoutedEventArgs e) => await CopyUserAsync(Node<ConnectionNode>(sender).Connection);

    private async void OnCopyPassword(object? sender, RoutedEventArgs e) => await CopyPasswordAsync(Node<ConnectionNode>(sender).Connection);

    private async void OnCopySelectedUser(object? sender, RoutedEventArgs e)
    {
        if (Tree.SelectedItem is ConnectionNode node)
            await CopyUserAsync(node.Connection);
    }

    private async void OnCopySelectedPassword(object? sender, RoutedEventArgs e)
    {
        if (Tree.SelectedItem is ConnectionNode node)
            await CopyPasswordAsync(node.Connection);
    }

    private async Task CopyUserAsync(ConnectionProfile connection)
    {
        if (await ResolveAsync(connection) is not { } resolved)
            return;
        if (resolved.UserName.Length == 0)
            await MessageDialog.ShowAsync(this, $"«{connection.Name}» no tiene usuario guardado.");
        else
            await Clipboard!.SetTextAsync(resolved.UserName);
    }

    private async Task CopyPasswordAsync(ConnectionProfile connection)
    {
        if (await ResolveAsync(connection) is not { } resolved)
            return;
        if (resolved.ProtectedPassword is not { } stored)
            await MessageDialog.ShowAsync(this, $"«{connection.Name}» no tiene contraseña guardada.");
        else if (_vault.Unprotect(stored) is not { } password)
            await MessageDialog.ShowAsync(this, "La contraseña guardada ya no se puede descifrar. Edita la conexión y escríbela otra vez.");
        else
            await SecretClipboard.CopyAsync(this, password);
    }

    private async Task<ConnectionProfile?> ResolveAsync(ConnectionProfile connection)
    {
        try
        {
            return _store.Resolve(connection);
        }
        catch (InvalidDataException ex)
        {
            await MessageDialog.ShowAsync(DialogOwner, ex.Message);
            return null;
        }
    }

    // ---- Consola ----

    private void InitializeConsole()
    {
        SetConsoleMenu(ConsoleButton, () => Tabs.SelectedItem as SessionTab);
        _services.Console.Changed += () =>
        {
            _settings = _settings with { ConsoleFontSize = _services.Console.FontSize, ConsoleColors = _services.Console.Colors };
            try
            {
                _settings.Save(_settingsPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Se ha cambiado igualmente; solo se perderá al cerrar.
            }
        };
    }

    private void SetConsoleMenu(Button button, Func<SessionTab?> getTab) => button.Click += (_, _) =>
    {
        if (getTab()?.Console is not { } console)
            return;
        var style = _services.Console;
        var colors = new MenuItem { Header = "Colores" };
        foreach (var name in ConsoleStyle.ColorNames)
        {
            var item = Item(name, null, () => style.ChangeColors(name));
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = name == style.Colors;
            colors.Items.Add(item);
        }

        new MenuFlyout
        {
            Items =
            {
                Item("Buscar…", "Ctrl+Mayús+F", () => Dispatcher.UIThread.Post(console.OpenSearch, DispatcherPriority.Background)),
                new Separator(),
                Item("Guardar el texto en un fichero…", null, async () => await SaveConsoleAsync(console, getTab()!)),
                console.IsRecording
                    ? Item("Parar la grabación", null, console.StopRecording)
                    : Item("Grabar en un fichero lo que salga…", null, async () => await RecordConsoleAsync(console, getTab()!)),
                new Separator(),
                Item("Letra más grande", "Ctrl y +", () => style.ChangeFontSize(1)),
                Item("Letra más pequeña", "Ctrl y -", () => style.ChangeFontSize(-1)),
                Item("Letra normal", "Ctrl y 0", () => style.ChangeFontSize(null)),
                colors,
            },
        }.ShowAt(button);

        static MenuItem Item(string text, string? keys, Action action)
        {
            var item = new MenuItem { Header = keys is null ? text : $"{text}   ({keys})" };
            item.Click += (_, _) => action();
            return item;
        }
    };

    private async Task SaveConsoleAsync(SshSession console, SessionTab tab)
    {
        // El de ahora: mientras se elige el fichero puede seguir llegando más.
        var text = console.GetText();
        using var file = await PickTextFileAsync(tab);
        if (file is null)
            return;
        try
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(DialogOwner, $"No se ha podido guardar: {ex.Message}");
        }
    }

    private async Task RecordConsoleAsync(SshSession console, SessionTab tab)
    {
        using var file = await PickTextFileAsync(tab);
        // Puede haberse cerrado mientras tanto.
        if (file is null || tab.Console != console)
            return;
        try
        {
            var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            console.StartRecording(stream, file.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(DialogOwner, $"No se ha podido crear el fichero: {ex.Message}");
        }
    }

    private Task<IStorageFile?> PickTextFileAsync(SessionTab tab) => DialogOwner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
    {
        Title = "Guardar la consola",
        SuggestedFileName = string.Join("_", $"{tab.Connection.Name} {DateTime.Now:yyyy-MM-dd HH-mm}".Split(Path.GetInvalidFileNameChars())),
        DefaultExtension = "txt",
        FileTypeChoices = [TextType],
    });

    // ---- Registro de accesos ----

    private void TrackAccess(SessionTab tab)
    {
        Guid? open = null;
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SessionTab.State))
                return;
            if (tab.State == SessionState.Connected && open is null && _settings.LogAccess)
            {
                open = _access.Start(CategoryOf(tab.Connection), tab.Connection.Name, tab.Kind, tab.Connection.Address, DateTimeOffset.Now);
            }
            else if (tab.State != SessionState.Connected && open is { } id)
            {
                _access.End(id, DateTimeOffset.Now);
                open = null;
            }
        };
    }

    private async void OnAccessLog(object? sender, RoutedEventArgs e) => await new AccessLogDialog(_access, _settings.LogAccess).ShowDialog(this);

    // ---- Comandos programados ----

    private void InitializeSchedules()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += (_, _) => _schedules.Tick();
        // Varios fallos a la vez, por ejemplo al caerse la VPN, son un solo aviso.
        var notify = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        notify.Tick += (_, _) =>
        {
            notify.Stop();
            LocalSystem.Notify(this, _newFailures.Count == 1 ? "Ha fallado un comando programado" : $"Han fallado {_newFailures.Count} comandos programados",
                string.Join('\n', _newFailures.Take(5)) + (_newFailures.Count > 5 ? "\n…" : ""));
            _newFailures.Clear();
        };
        _schedules.Failed += (schedule, server) =>
        {
            _newFailures.Add($"{schedule.Name}: {server.Name}");
            notify.Start();
        };
        _schedules.Changed += () =>
        {
            var failed = _schedules.FailedCount;
            FailuresButton.IsVisible = failed > 0;
            FailuresButton.Content = $"Fallos: {failed}";
        };
        Opened += (_, _) => timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            notify.Stop();
            _schedules.Stop();
        };
    }

    private ScheduleRunner CreateScheduleRunner() => new(() => _store.Schedules, _store.Find, PrepareSilently, _services with
    {
        AskSecret = (_, _) => Task.FromResult<string?>(null),
        GetPassword = connection => Task.FromResult(ReadPassword(connection) is var password && password is null && connection.PrivateKeyPath.Length == 0
            ? (false, null) : (true, password)),
    });

    private (ConnectionProfile Connection, string? Password) PrepareSilently(ConnectionProfile connection)
    {
        connection = _store.Resolve(connection);
        var password = ReadPassword(connection);
        return password is not null || connection.PrivateKeyPath.Length > 0 ? (connection, password)
            : throw new InvalidDataException("Esta conexión no tiene la contraseña guardada, y los comandos programados no la pueden pedir.");
    }

    private string? ReadPassword(ConnectionProfile connection) => connection.ProtectedPassword is { } stored ? _vault.Unprotect(stored) : null;

    private async void OnSchedules(object? sender, RoutedEventArgs e)
    {
        var servers = _store.Categories.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(category => category.Connections.Where(c => c.Protocol == ConnectionProtocol.Ssh)
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new SchedulesDialog.Server(c.Id, c.Name, category.Name))).ToList();
        await new SchedulesDialog(_store.Schedules, servers, _schedules, SaveAsync).ShowDialog(this);
    }

    private async void OnEditCommands(object? sender, RoutedEventArgs e) => await EditCommandsAsync(this);
}
