using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Platform;
using RemoteConnect.Sessions;
using Renci.SshNet;

namespace RemoteConnect.Windows.Tests;

/// <summary>
/// Usa el control de Escritorio remoto de verdad. La prueba contra un servidor necesita REMOTECONNECT_TEST_HOST,
/// REMOTECONNECT_TEST_USER y REMOTECONNECT_TEST_PASSWORD, y la de SSH, REMOTECONNECT_TEST_SSH_USER; sin ellas se omite esa parte.
/// </summary>
public class WindowsSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void Dpapi_round_trips()
    {
        var protector = LocalSystem.CreateProtector("");
        Assert.Equal("contraseña ñ", protector.Unprotect(protector.Protect("contraseña ñ")));
        Assert.Null(protector.Unprotect("AAAA"));
    }

    [Fact]
    public void Sessions_connect_resize_and_report_errors() => RunOnUiThread(async () =>
    {
        var unreachable = new ConnectionProfile { Name = "cerrado", Host = "127.0.0.1", Port = 1, UserName = "x" };
        var (_, _, ended, _) = Open(unreachable, "x");
        var end = await ended.WaitAsync(Timeout);
        Assert.False(string.IsNullOrWhiteSpace(end.Message));

        if (Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_HOST") is not { Length: > 0 } host)
            return;

        var profile = new ConnectionProfile
        {
            Name = "real", Host = host, VerifyServer = false, DriveSharing = DriveSharing.Selected, SharedFolders = [@"C:\"],
            UserName = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_USER")!,
        };
        var (window, connected, realEnded, connections) = Open(profile, Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_PASSWORD")!);
        var first = await Task.WhenAny(connected, realEnded).WaitAsync(Timeout);
        Assert.True(first == connected, realEnded.IsCompleted ? realEnded.Result.Message ?? "terminó sin mensaje" : "");

        // Empieza a cambiar mientras el servidor aún inicia la sesión, que es cuando lo rechaza.
        const int changes = 5;
        for (var i = 0; i < changes; i++)
        {
            window.Width = i % 2 == 0 ? 1100 : 900;
            window.Height = i % 2 == 0 ? 800 : 600;
            await Task.WhenAny(realEnded, Task.Delay(TimeSpan.FromSeconds(i == changes - 1 ? 35 : 5)));
            Assert.False(realEnded.IsCompleted, $"Se cerró en el cambio {i}: {(realEnded.IsCompleted ? realEnded.Result.Message ?? "sin mensaje" : "")}");
        }

        // Más de 30 s después del último cambio: si el servidor no lo hubiera aceptado, se habría reconectado.
        Assert.Equal(1, connections());

        // Cambiar de ventana, en los dos sentidos, tampoco la corta.
        var session = (Control)window.Content!;
        var other = new Window { Width = 1000, Height = 700, Content = new Panel() };
        other.Show();
        window.Content = null;
        ((Panel)other.Content).Children.Add(session);
        await Task.WhenAny(realEnded, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.False(realEnded.IsCompleted, $"Se cerró al cambiar de ventana: {(realEnded.IsCompleted ? realEnded.Result.Message ?? "sin mensaje" : "")}");
        ((Panel)other.Content).Children.Clear();
        window.Content = session;
        await Task.WhenAny(realEnded, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.False(realEnded.IsCompleted, $"Se cerró al volver: {(realEnded.IsCompleted ? realEnded.Result.Message ?? "sin mensaje" : "")}");
        Assert.Equal(1, connections());
        other.Close();
        window.Close();
    });

    /// <summary>La librería cambia de modo en todo el proceso al usar una puerta de enlace.</summary>
    [Fact]
    public void Sessions_with_and_without_gateway_can_be_mixed() => RunOnUiThread(async () =>
    {
        var direct = new ConnectionProfile { Name = "cerrado", Host = "127.0.0.1", Port = 1, UserName = "x" };
        foreach (var gateway in (bool[])[false, true, false, true])
        {
            var (_, _, ended, _) = Open(gateway ? direct with { GatewayHost = "127.0.0.1", GatewayPort = 1 } : direct, "x",
                gateway ? new GatewayAccount(@"X\ana", "x") : null);
            var end = await ended.WaitAsync(Timeout);
            Assert.False(string.IsNullOrWhiteSpace(end.Message));
            Assert.DoesNotContain("No se ha podido iniciar", end.Message);
        }
    });

    [Fact]
    public void Every_window_opens() => RunOnUiThread(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("remoteconnect-tests").FullName;
        var store = ConnectionStore.Load(Path.Combine(folder, "connections.json"));
        var vault = new SecretVault(store, LocalSystem.CreateProtector(folder));
        var credential = new Credential { Name = "Cuenta", UserName = "ana", ProtectedPassword = vault.Protect("contraseña ñ") };
        store.PutCredential(credential);
        foreach (var protocol in Enum.GetValues<ConnectionProtocol>())
        {
            store.Put(new ConnectionProfile
            {
                Name = protocol.ToString(), Protocol = protocol, Host = "srv", Favorite = protocol == ConnectionProtocol.Ssh, CredentialId = credential.Id,
            }, "Cliente");
        }

        vault.SetMasterPassword("maestra ñ");
        store = ConnectionStore.Load(Path.Combine(folder, "connections.json"));
        vault = new SecretVault(store, LocalSystem.CreateProtector(folder));
        await ShowAsync(new UnlockWindow(vault));
        Assert.True(vault.Unlock("maestra ñ"));
        Assert.Equal("contraseña ñ", vault.Unprotect(store.Credentials[0].ProtectedPassword!));

        var recent = new RecentConnections(Path.Combine(folder, "recent.json"));
        recent.Add(store.Categories[0].Connections[0].Id);
        await ShowAsync(new MainWindow(store, vault, new HostKeyStore(Path.Combine(folder, "known_hosts.json")), recent, Path.Combine(folder, "settings.json")));
        var main = new MainWindow(store, vault, new HostKeyStore(Path.Combine(folder, "known_hosts.json")), recent, Path.Combine(folder, "settings.json"));
        main.Show();
        await Task.Delay(500);
        main.Lock();
        await Task.Delay(500);
        Assert.True(main.IsLocked);
        main.Close();
        Task<Credential?> NoEdit(Window owner, Credential edited) => Task.FromResult<Credential?>(null);
        foreach (var connection in store.Categories[0].Connections)
            await ShowAsync(new ConnectionDialog(connection, "Cliente", store, vault, NoEdit));
        await ShowAsync(new CredentialsDialog(store, NoEdit, (_, _) => Task.CompletedTask, null));
        await ShowAsync(new CredentialDialog(credential, vault, _ => false));
        await ShowAsync(new MasterPasswordDialog(vault));
        await ShowAsync(new ExportDialog());
        await ShowAsync(new OptionsDialog(new AppSettings(), true, null));
        List<SavedCommand> commands = [new() { Name = "Disco", Text = "df -h" }];
        await ShowAsync(new CommandsDialog(commands, () => Task.CompletedTask));
        await ShowAsync(new CommandDialog(commands[0], _ => false));
        await ShowAsync(new RunCommandDialog([new(store.Categories[0].Connections[2], "Cliente", true)], () => commands, _ => Task.CompletedTask,
            _ => Task.FromResult<(ConnectionProfile, string?)?>(null), null!));
        var server = store.Categories[0].Connections[2];
        List<ScheduledCommand> schedules = [new() { Name = "Disco", Text = "df", Servers = [server.Id] }];
        List<SchedulesDialog.Server> servers = [new(server.Id, server.Name, "Cliente")];
        var runner = new ScheduleRunner(() => schedules, store.Find, c => (c, null), null!);
        await ShowAsync(new SchedulesDialog(schedules, servers, runner, () => Task.CompletedTask));
        await ShowAsync(new ScheduleDialog(schedules[0], servers));
        var log = new AccessLog(Path.Combine(folder, "access.jsonl"));
        log.End(log.Start("Cliente", "srv", "RDP", "srv", DateTimeOffset.Now.AddHours(-1)), DateTimeOffset.Now);
        await ShowAsync(new AccessLogDialog(log, true));

        // Con una lista en uso, la ventana principal la sincroniza sola.
        var cloud = Directory.CreateDirectory(Path.Combine(folder, "nube")).FullName;
        var list = SyncFolder.Create(cloud, "Mis equipos ñ", everything: true, sharePasswords: true, "clave de la lista");
        store.SyncLists.Add(list with { ProtectedPassword = vault.Protect("clave de la lista") });
        main = new MainWindow(store, vault, new HostKeyStore(Path.Combine(folder, "known_hosts.json")), recent, Path.Combine(folder, "settings.json"));
        main.Show();
        for (var i = 0; i < 100 && Directory.GetFiles(list.Folder, "*" + SyncFolder.Extension).Length == 0; i++)
            await Task.Delay(100);
        main.Close();
        var otherStore = ConnectionStore.Load(Path.Combine(folder, "otro.json"));
        var joined = SyncFolder.Open(cloud, "clave de la lista");
        otherStore.SyncLists.Add(joined);
        using (var link = SyncLink.Open(joined, "clave de la lista", folder, "OTRO"))
        {
            link.Read();
            link.Apply(otherStore, LocalSystem.CreateProtector(folder), DateTime.UtcNow);
            link.Save();
            otherStore.Categories.Clear();
            Assert.Equal(Enum.GetValues<ConnectionProtocol>().Length, link.Document.Entries.Count(e => e.Kind == SyncKind.Connection));
            link.Read();
            link.Apply(otherStore, LocalSystem.CreateProtector(folder), DateTime.UtcNow);
            await ShowAsync(new RecoverDialog("Mis equipos", () => link.Document, _ => Task.FromResult(true)));
        }

        Task Nothing(Window owner) => Task.CompletedTask;
        Task NothingWith(Window owner, Guid id) => Task.CompletedTask;
        await ShowAsync(new SyncDialog(() => [new(list, new SyncStatus("No se encuentra la carpeta.", null), 0), new(joined, new SyncStatus(null, DateTime.Now), 0)],
            Nothing, Nothing, NothingWith, NothingWith, () => Task.CompletedTask));
        await ShowAsync(new CreateSyncDialog(store.Categories, false));
        await ShowAsync(new CreateSyncDialog(store.Categories, true));
        await ShowAsync(new JoinSyncDialog());
        await ShowAsync(new ShareDialog("Cliente", [list with { Everything = false }], null));

        var clip = new Window { Width = 300, Height = 200 };
        clip.Show();
        await SecretClipboard.CopyAsync(clip, "secreta ñ");
        Assert.Equal("secreta ñ", await clip.Clipboard!.TryGetTextAsync());
        Assert.True(SecretClipboard.IsPending);
        await SecretClipboard.ClearAsync();
        Assert.True(string.IsNullOrEmpty(await clip.Clipboard!.TryGetTextAsync()));
        LocalSystem.Notify(clip, "título", "mensaje");
        clip.Close();
        Assert.Throws<IOException>(() => LocalSystem.OpenInEditor(Path.Combine(folder, "no existe.exe"), "a"));
        Assert.NotNull(LocalSystem.GetIdleTime());
        Assert.Empty(LocalSystem.ReadPuttySessions().Categories);
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(PuttySessions.RegistryPath + @"\mi%20web"))
        {
            key.SetValue("HostName", "web");
            key.SetValue("PortNumber", 2200);
        }

        var putty = LocalSystem.ReadPuttySessions().Complete("ana").Categories[0].Connections[0].Connection;
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(PuttySessions.RegistryPath);
        Assert.Equal(("mi web", "web", 2200, "ana"), (putty.Name, putty.Host, putty.Port, putty.UserName));
    });

    [Fact]
    public void Ssh_console_files_and_tunnels_work() => RunOnUiThread(async () =>
    {
        if (Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_SSH_USER") is not { Length: > 0 } user)
            return;

        var password = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_PASSWORD")!;
        var folder = Directory.CreateTempSubdirectory("remoteconnect-tests").FullName;
        var ssh = new ConnectionProfile
        {
            Name = "ssh", Protocol = ConnectionProtocol.Ssh, Host = "127.0.0.1", Port = 22, UserName = user, VerifyServer = false,
        };
        var services = new SessionServices(new HostKeyStore(Path.Combine(folder, "known_hosts.json")),
            (_, _) => Task.FromResult<string?>(null), _ => Task.FromResult((true, (string?)password)), _ => [ssh]);

        await ConnectAsync(new SessionTab(ssh, false, services), password);
        // «sort» lee la entrada: si no se cerrase, se quedaría esperando. Vale igual para cmd y para sh.
        var command = await RemoteCommand.RunAsync(ssh, password, "echo hola& sort", services, CancellationToken.None).WaitAsync(Timeout);
        Assert.Equal((0, "hola"), (command.ExitCode, command.Output.Trim()));
        await ConnectAsync(new SessionTab(ssh, true, services), password);
        await ConnectAsync(new SessionTab(ssh with { Id = Guid.NewGuid(), TunnelId = ssh.Id }, false, services), password);
        await ConnectAsync(new SessionTab(new ConnectionProfile
        {
            Name = "rdp por túnel", Host = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_HOST")!, VerifyServer = false, TunnelId = ssh.Id,
            UserName = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_USER")!,
        }, false, services), password);

        await ConnectAsync(new SessionTab(new ConnectionProfile
        {
            Name = "rdp en segundo plano", Host = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_HOST")!, VerifyServer = false,
            UserName = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_USER")!,
        }, false, services), password, hidden: true);

        var source = Directory.CreateDirectory(Path.Combine(folder, "envío")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "sub", "vacía"));
        var content = new byte[3_000_000];
        Random.Shared.NextBytes(content);
        await File.WriteAllBytesAsync(Path.Combine(source, "sub", "año.bin"), content);
        using var client = await new SshConnector(ssh, password, services, new Endpoint(ssh.Host, ssh.Port))
            .ConnectAsync(info => new SftpClient(info), CancellationToken.None);
        var home = client.WorkingDirectory;
        var upload = await SftpTransfer.PlanUploadAsync(client, [source], home, CancellationToken.None);
        Assert.Empty(await SftpTransfer.UploadAsync(client, upload, new TransferProgress(0), CancellationToken.None));

        var remote = (await SftpTransfer.ListAsync(client, home, CancellationToken.None)).FindAll(f => f.Name == "envío");
        var target = Directory.CreateDirectory(Path.Combine(folder, "vuelta")).FullName;
        var download = await SftpTransfer.PlanDownloadAsync(client, remote, target, CancellationToken.None);
        Assert.Empty(download.Problems);
        Assert.Empty(await SftpTransfer.DownloadAsync(client, download, new TransferProgress(0), CancellationToken.None));
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(target, "envío", "sub", "año.bin")));
        Assert.True(Directory.Exists(Path.Combine(target, "envío", "sub", "vacía")));

        var again = await SftpTransfer.PlanUploadAsync(client, [source], home, CancellationToken.None);
        Assert.True(Assert.Single(again.Files).Exists);
        await SftpTransfer.DeleteAsync(client, remote, CancellationToken.None);
        Assert.DoesNotContain(await SftpTransfer.ListAsync(client, home, CancellationToken.None), f => f.Name == "envío");
    });

    /// <summary>Cambiar el reparto de la pantalla no debe cortar las sesiones, que son ventanas nativas.</summary>
    [Fact]
    public void Split_screen_keeps_sessions() => RunOnUiThread(async () =>
    {
        if (Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_HOST") is not { Length: > 0 } host
            || Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_SSH_USER") is not { Length: > 0 } sshUser)
            return;
        var folder = Directory.CreateTempSubdirectory("remoteconnect-tests").FullName;
        var store = ConnectionStore.Load(Path.Combine(folder, "connections.json"));
        var vault = new SecretVault(store, LocalSystem.CreateProtector(folder));
        var password = vault.Protect(Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_PASSWORD")!);
        var rdp = new ConnectionProfile
        {
            Name = "rdp", Host = host, VerifyServer = false, ProtectedPassword = password,
            UserName = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_USER")!,
        };
        var ssh = new ConnectionProfile
        {
            Name = "ssh", Protocol = ConnectionProtocol.Ssh, Host = "127.0.0.1", Port = 22, UserName = sshUser, VerifyServer = false,
            ProtectedPassword = password,
        };
        store.Put(rdp, "Cliente");
        store.Put(ssh, "Cliente");
        var main = new MainWindow(store, vault, new HostKeyStore(Path.Combine(folder, "known_hosts.json")),
            new RecentConnections(Path.Combine(folder, "recent.json")), Path.Combine(folder, "settings.json"));
        main.Show();
        await main.OpenAsync(rdp);
        await main.OpenAsync(ssh);
        var (first, second) = (main.AllSessions.First(), main.AllSessions.Last());
        for (var i = 0; i < Timeout.TotalSeconds * 10 && main.AllSessions.Any(s => s.State == SessionState.Connecting); i++)
            await Task.Delay(200);
        await CheckAsync(false, true);
        main.Split(1, 2);
        await CheckAsync(true, true);
        var stolen = false;
        Assert.True(second.View.IsActive);
        main.Activate();
        var area = first.View.PointToScreen(new Avalonia.Point(first.View.Bounds.Width / 2, first.View.Bounds.Height / 2));
        // Si se queda con el teclado por su cuenta, se le quita; si tiene el ratón encima, es que se ha pulsado en él.
        await StealFocusAsync(0, 0);
        Assert.True(second.View.IsActive && !(main.IsActive && first.HasNativeFocus), $"{main.IsActive} {first.HasNativeFocus} {second.View.IsActive}");
        await StealFocusAsync(area.X, area.Y);
        Assert.True(first.View.IsActive && !second.View.IsActive, $"{main.IsActive} {first.HasNativeFocus} {first.HasNativePointer} {stolen}");
        main.Split(2, 2);
        await CheckAsync(true, true);
        var window = main.Detach(first);
        await CheckAsync(true, true);
        main.Attach(window);
        await CheckAsync(true, true);
        main.Split(1, 1);
        await CheckAsync(true, false);
        foreach (var session in main.AllSessions)
            session.Stop();
        main.Close();

        var entries = new AccessLog(Path.Combine(folder, "access.jsonl")).Read();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.NotNull(e.End));

        // Con menos espera que entre dos comprobaciones de la ventana, para que la segunda vez llegue justo después de la primera.
        async Task StealFocusAsync(int x, int y)
        {
            System.Windows.Forms.Cursor.Position = new System.Drawing.Point(x, y);
            first.View.IsActive = true;
            first.Focus();
            stolen = first.HasNativeFocus;
            first.View.IsActive = false;
            for (var i = 0; i < 100 && (x == 0 ? first.HasNativeFocus : !first.View.IsActive); i++)
                await Task.Delay(20);
        }

        async Task CheckAsync(bool firstVisible, bool secondVisible)
        {
            await Task.Delay(2500);
            foreach (var session in new[] { first, second })
                Assert.True(session.State == SessionState.Connected, $"{session.Title}: {session.State} {GetMessage(session)}");
            Assert.Equal((firstVisible, secondVisible), (first.View.IsVisible, second.View.IsVisible));
        }
    });

    private static async Task ShowAsync(Window window)
    {
        window.Show();
        await Task.Delay(500);
        Assert.True(window.IsVisible && window.Bounds is { Width: > 100, Height: > 50 }, window.GetType().Name);
        window.Close();
    }

    private static string GetMessage(SessionTab tab) =>
        string.Join(' ', tab.View.GetLogicalDescendants().OfType<SelectableTextBlock>().Select(t => t.Text));

    private static async Task ConnectAsync(SessionTab tab, string password, bool hidden = false)
    {
        var window = new Window { Width = 900, Height = 600, Content = new Panel { Children = { tab.View } } };
        tab.View.IsVisible = !hidden;
        window.Show();
        await Task.Delay(200);
        tab.Start(tab.Connection, password);
        for (var i = 0; i < Timeout.TotalSeconds * 10 && tab.State == SessionState.Connecting; i++)
            await Task.Delay(200);
        // Un momento más, por si se corta nada más conectar o al mostrarla.
        tab.View.IsVisible = true;
        await Task.Delay(2000);
        Assert.True(tab.State == SessionState.Connected, $"{tab.Title}: {tab.State} {GetMessage(tab)}");
        tab.Stop();
        window.Close();
    }

    private static (Window Window, Task Connected, Task<SessionEnd> Ended, Func<int> Connections) Open(
        ConnectionProfile profile, string password, GatewayAccount? gateway = null)
    {
        var connected = new TaskCompletionSource();
        var ended = new TaskCompletionSource<SessionEnd>();
        var session = LocalSystem.CreateRdpSession(profile, password, gateway);
        var connections = 0;
        session.Connected += () =>
        {
            connections++;
            connected.TrySetResult();
        };
        session.Ended += e => ended.TrySetResult(e);
        var window = new Window { Width = 900, Height = 600, Content = session };
        window.Show();
        return (window, connected.Task, ended.Task, () => connections);
    }

    /// <summary>Avalonia solo se puede iniciar una vez por proceso: todas las pruebas comparten su hilo.</summary>
    private static readonly Lazy<Dispatcher> UiThread = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            Program.BuildAvaloniaApp().SetupWithoutStarting();
            ready.SetResult(Dispatcher.UIThread);
            Dispatcher.UIThread.MainLoop(CancellationToken.None);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    private static void RunOnUiThread(Func<Task> test) => UiThread.Value.InvokeAsync(test).GetAwaiter().GetResult();
}
