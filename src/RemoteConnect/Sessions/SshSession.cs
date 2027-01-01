using System.Net.Sockets;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Renci.SshNet;
using Renci.SshNet.Common;
using SvcSystems.UI.Terminal;

namespace RemoteConnect.Sessions;

/// <summary>Consola SSH en un terminal propio.</summary>
internal sealed class SshSession : Decorator, IRemoteSession
{
    private readonly SshConnector _connector;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TerminalControlModel _model = new(new TerminalOptions { TermName = "xterm-256color", Scrollback = 10_000 });
    private readonly TerminalControl _terminal;

    /// <summary>Envíos en orden y fuera del hilo de la interfaz: SSH.NET bloquea si el servidor no lee.</summary>
    private readonly Channel<Action<ShellStream>> _outgoing = Channel.CreateUnbounded<Action<ShellStream>>(new() { SingleReader = true });

    private bool _started;
    private bool _ended;

    public SshSession(SshConnector connector)
    {
        _connector = connector;
        _model.UserInput += (_, e) => Send(e.Data.ToArray());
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

    /// <summary>Escribe el comando en la consola y lo ejecuta.</summary>
    public void Run(string command)
    {
        var data = System.Text.Encoding.UTF8.GetBytes(command.ReplaceLineEndings("\n").TrimEnd('\n').Replace('\n', '\r') + "\r");
        Send(data);
        FocusRemote();
    }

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

    private void Send(byte[] data) => _outgoing.Writer.TryWrite(shell =>
    {
        shell.Write(data, 0, data.Length);
        shell.Flush();
    });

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
        try
        {
            using var client = await _connector.ConnectAsync(_cancellation.Token);
            end = await Task.Run(() => RunShellAsync(client));
        }
        catch (SessionException ex)
        {
            end = ex.End;
        }
        catch (Exception ex) when (SshConnector.IsExpected(ex))
        {
            end = new SessionEnd($"No se ha podido abrir la consola: {ex.Message}");
        }

        if (_ended)
            return;
        Disconnect();
        Ended?.Invoke(end);
    }

    private async Task<SessionEnd> RunShellAsync(SshClient client)
    {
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
}
