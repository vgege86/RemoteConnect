using System.Net.Sockets;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using RemoteConnect.Core;
using Renci.SshNet;
using Renci.SshNet.Common;
using SvcSystems.UI.Terminal;

namespace RemoteConnect.Sessions;

/// <summary>Consola SSH en un terminal propio.</summary>
internal sealed class SshSession : Decorator, IRemoteSession
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(30);

    private readonly ConnectionProfile _connection;
    private readonly string? _password;
    private readonly SessionServices _services;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TerminalControlModel _model = new(new TerminalOptions { TermName = "xterm-256color", Scrollback = 10_000 });
    private readonly TerminalControl _terminal;

    /// <summary>Envíos en orden y fuera del hilo de la interfaz: SSH.NET bloquea si el servidor no lee.</summary>
    private readonly Channel<Action<ShellStream>> _outgoing = Channel.CreateUnbounded<Action<ShellStream>>(new() { SingleReader = true });

    private bool _started;
    private bool _ended;

    public SshSession(ConnectionProfile connection, string? password, SessionServices services)
    {
        _connection = connection;
        _password = password;
        _services = services;
        _model.UserInput += (_, e) =>
        {
            var data = e.Data.ToArray();
            _outgoing.Writer.TryWrite(shell =>
            {
                shell.Write(data, 0, data.Length);
                shell.Flush();
            });
        };
        _model.SizeChanged += (_, e) => _outgoing.Writer.TryWrite(shell => shell.ChangeWindowSize((uint)e.Cols, (uint)e.Rows, 0, 0));
        _terminal = new TerminalControl
        {
            Model = _model,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, Liberation Mono, monospace"),
            FontSize = 14,
            Margin = new Thickness(4),
        };
        // Antes que el terminal, que si no enviaría la tecla al servidor.
        _terminal.AddHandler(KeyDownEvent, OnTerminalKeyDown, RoutingStrategies.Tunnel);
        // Como en otras consolas, el botón derecho copia la selección o, si no la hay, pega.
        _terminal.ContextRequested += (_, _) => _ = _terminal.HasSelection ? CopyAsync() : _terminal.PasteFromClipboardAsync();
        Child = _terminal;
    }

    public event Action? Connected;

    public event Action<SessionEnd>? Ended;

    public Control View => this;

    public void FocusRemote() => _terminal.Focus();

    public void Disconnect()
    {
        _ended = true;
        _outgoing.Writer.TryComplete();
        _cancellation.Cancel();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_started)
            return;
        _started = true;
        _ = RunAsync();
    }

    private async void OnTerminalKeyDown(object? sender, KeyEventArgs e)
    {
        // El terminal quita la selección con cualquier tecla, también al empezar a pulsar Ctrl+Mayús+C.
        if (_terminal.HasSelection && e.Key is (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift))
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift) || e.Key is not (Key.C or Key.V))
            return;
        e.Handled = true;
        if (e.Key == Key.C)
            await CopyAsync();
        else
            await _terminal.PasteFromClipboardAsync();
    }

    /// <summary>El terminal incluye los espacios que rellenan cada línea hasta el borde: aquí se quitan.</summary>
    private async Task CopyAsync()
    {
        var text = string.Join('\n', _terminal.SelectedText.ReplaceLineEndings("\n").Split('\n').Select(line => line.TrimEnd()));
        _model.ClearSelection();
        if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    private async Task RunAsync()
    {
        SessionEnd end;
        var hostKey = new HostKeyCheck(_connection, _services.HostKeys);
        try
        {
            if (await CreateAuthenticationAsync() is not { } authentication)
                end = new SessionEnd(null);
            else
                end = await Task.Run(() => RunShellAsync(authentication, hostKey));
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException or UnauthorizedAccessException
            or OperationCanceledException or ObjectDisposedException or InvalidDataException or NotSupportedException)
        {
            end = hostKey.Rejection ?? new SessionEnd(Describe(ex));
        }

        if (_ended)
            return;
        Disconnect();
        Ended?.Invoke(end);
    }

    private async Task<SessionEnd> RunShellAsync(AuthenticationMethod[] authentication, HostKeyCheck hostKey)
    {
        var info = new ConnectionInfo(_connection.Host, _connection.Port, _connection.UserName, authentication) { Timeout = ConnectTimeout };
        using var client = new SshClient(info) { KeepAliveInterval = KeepAlive };
        client.HostKeyReceived += (_, e) => e.CanTrust = hostKey.Accept(e.HostKeyName, e.FingerPrintSHA256);
        await client.ConnectAsync(_cancellation.Token);

        var size = await Dispatcher.UIThread.InvokeAsync(() => (_model.Terminal.Cols, _model.Terminal.Rows));
        using var shell = client.CreateShellStream("xterm-256color", (uint)size.Cols, (uint)size.Rows, 0, 0, 64 * 1024);
        await using var stop = _cancellation.Token.Register(shell.Dispose);
        var writer = SendOutgoingAsync(shell);
        Dispatcher.UIThread.Post(() => Connected?.Invoke());

        var buffer = new byte[32 * 1024];
        int read;
        // Se espera a que el terminal lo procese antes de leer más, para no acumular salida sin límite.
        while ((read = shell.Read(buffer, 0, buffer.Length)) > 0)
            await Dispatcher.UIThread.InvokeAsync(() => _model.Feed(buffer, read), DispatcherPriority.Background);

        var closedByUser = client.IsConnected;
        _outgoing.Writer.TryComplete();
        await writer;
        return new SessionEnd(closedByUser ? null : "Se ha cortado la conexión con el servidor.");
    }

    private async Task SendOutgoingAsync(ShellStream shell)
    {
        try
        {
            await foreach (var send in _outgoing.Reader.ReadAllAsync())
                send(shell);
        }
        catch (Exception ex) when (ex is SshException or IOException or ObjectDisposedException or SocketException)
        {
            // La lectura detecta el mismo corte e informa de él.
        }
    }

    // ---- Identificación ----

    /// <returns><c>null</c> si el usuario cancela.</returns>
    private async Task<AuthenticationMethod[]?> CreateAuthenticationAsync()
    {
        var user = _connection.UserName;
        if (_connection.PrivateKeyPath.Length > 0)
        {
            if (await LoadKeyAsync(_connection.PrivateKeyPath) is not { } key)
                return null;
            return [new PrivateKeyAuthenticationMethod(user, key), Interactive(null)];
        }

        var password = _password ?? "";
        return [new PasswordAuthenticationMethod(user, password), Interactive(password)];
    }

    private async Task<PrivateKeyFile?> LoadKeyAsync(string path)
    {
        try
        {
            return string.IsNullOrEmpty(_password) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, _password);
        }
        catch (SshPassPhraseNullOrEmptyException)
        {
            var passphrase = await _services.AskSecret(_connection.Name, "Contraseña de la clave privada");
            return passphrase is null ? null : new PrivateKeyFile(path, passphrase);
        }
    }

    /// <summary>Preguntas del servidor: la primera suele ser la contraseña; las demás, un código de verificación.</summary>
    private KeyboardInteractiveAuthenticationMethod Interactive(string? password)
    {
        var method = new KeyboardInteractiveAuthenticationMethod(_connection.UserName);
        method.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                if (!prompt.IsEchoed && password is not null)
                {
                    prompt.Response = password;
                    password = null;
                    continue;
                }

                // Este evento es síncrono y llega en un hilo de SSH.NET.
                prompt.Response = Dispatcher.UIThread.InvokeAsync(() => _services.AskSecret(_connection.Name, prompt.Request.Trim()))
                    .GetAwaiter().GetResult() ?? "";
            }
        };
        return method;
    }

    private string Describe(Exception exception) => exception switch
    {
        SshAuthenticationException => _connection.PrivateKeyPath.Length > 0
            ? "El servidor no acepta el usuario o la clave privada."
            : "El servidor no acepta el usuario o la contraseña.",
        SocketException socket => SessionServices.Describe(socket, _connection),
        SshOperationTimeoutException or OperationCanceledException => SessionServices.TimedOut(_connection),
        FileNotFoundException or DirectoryNotFoundException => $"No se encuentra la clave privada «{_connection.PrivateKeyPath}» en este equipo.",
        _ => $"No se ha podido conectar: {exception.Message}",
    };

    /// <summary>Decide si se confía en el servidor y, si no, prepara lo que se le explica al usuario.</summary>
    private sealed class HostKeyCheck(ConnectionProfile connection, HostKeyStore store)
    {
        public SessionEnd? Rejection { get; private set; }

        public bool Accept(string algorithm, string fingerprint)
        {
            if (!connection.VerifyServer)
                return true;
            HostKeyStatus status;
            try
            {
                status = store.Check(connection.Host, connection.Port, fingerprint);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Rejection = new SessionEnd(ex.Message);
                return false;
            }

            if (status == HostKeyStatus.Trusted)
                return true;

            var details = $"\n\nHuella ({algorithm}):\nSHA256:{fingerprint}";
            void Trust() => store.Trust(connection.Host, connection.Port, fingerprint);
            Rejection = status == HostKeyStatus.Unknown
                ? new SessionEnd("Es la primera vez que te conectas a este servidor. Comprueba que la huella es la suya antes de continuar."
                    + details, new SessionRemedy("Confiar y conectar", Trust))
                : new SessionEnd("La clave del servidor ha cambiado desde la última conexión. Es normal si se ha reinstalado el equipo, "
                    + "pero también podría ser alguien haciéndose pasar por él." + details, new SessionRemedy("Confiar en la nueva clave", Trust));
            return false;
        }
    }
}
