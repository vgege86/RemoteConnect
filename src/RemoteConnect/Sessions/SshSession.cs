using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
    private readonly ConsoleStyle _style;
    private readonly TerminalControlModel _model = new(new TerminalOptions { TermName = "xterm-256color", Scrollback = 10_000 });
    private readonly TerminalControl _terminal;
    private readonly DockPanel _searchBar;
    private readonly TextBox _searchBox = new() { PlaceholderText = "Buscar en la consola", Width = 260 };
    private readonly TextBlock _searchResult = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly DockPanel _recordingBar;
    private readonly TextBlock _recordingText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };

    private SshConnector _connector;
    private Connection? _connection;
    private (StreamWriter Writer, TerminalText Text)? _recording;
    private bool _started;

    public SshSession(SshConnector connector, ConsoleStyle style)
    {
        _connector = connector;
        _style = style;
        _model.UserInput += (_, e) => Send(e.Data.ToArray());
        _model.SizeChanged += (_, e) => _connection?.Outgoing.Writer.TryWrite(shell => shell.ChangeWindowSize((uint)e.Cols, (uint)e.Rows, 0, 0));
        _terminal = new TerminalControl
        {
            Model = _model,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, Liberation Mono, monospace"),
            FontSize = style.FontSize,
            Margin = new Thickness(4),
        };
        // Antes que el terminal, que si no enviaría la tecla al servidor.
        _terminal.AddHandler(KeyDownEvent, OnTerminalKeyDown, RoutingStrategies.Tunnel);
        _terminal.AddHandler(PointerWheelChangedEvent, OnTerminalWheel, RoutingStrategies.Tunnel);
        // Como en otras consolas, el botón derecho copia la selección o, si no la hay, pega.
        _terminal.ContextRequested += (_, _) => _ = _terminal.HasSelection ? CopyAsync() : _terminal.PasteFromClipboardAsync();

        _searchBox.TextChanged += (_, _) => Search();
        _searchBox.KeyDown += OnSearchKeyDown;
        _searchBar = Bar(_searchBox, Flat("↑", "Anterior", () => FindNext(false)), Flat("↓", "Siguiente", () => FindNext(true)), _searchResult,
            Flat("✕", "Cerrar la búsqueda", CloseSearch));
        _recordingBar = Bar(_recordingText, Flat("Parar", null, StopRecording));
        Child = new DockPanel { Children = { _searchBar, _recordingBar, new Border { Child = _terminal } } };
        // El margen del terminal, del color de su fondo.
        ((Border)((DockPanel)Child).Children[2])[!Border.BackgroundProperty] =
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SvcSystems.UI.TerminalColor0");

        static DockPanel Bar(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(6, 4) };
            row.Children.AddRange(controls);
            var bar = new DockPanel { Children = { row }, IsVisible = false };
            bar[!Panel.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SystemControlBackgroundAltHighBrush");
            DockPanel.SetDock(bar, Dock.Top);
            return bar;
        }

        static Button Flat(string text, string? name, Action action)
        {
            var button = new Button { Content = text, Classes = { "flat" } };
            if (name is not null)
            {
                ToolTip.SetTip(button, name);
                Avalonia.Automation.AutomationProperties.SetName(button, name);
            }

            button.Click += (_, _) => action();
            return button;
        }
    }

    public event Action? Connected;

    /// <summary>Se puede volver a producir tras <see cref="Restart"/>.</summary>
    public event Action<SessionEnd>? Ended;

    public Control View => this;

    public bool IsRecording => _recording is not null;

    public void FocusRemote() => _terminal.Focus();

    /// <summary>Escribe el comando en la consola y lo ejecuta.</summary>
    public void Run(string command)
    {
        var data = Encoding.UTF8.GetBytes(command.ReplaceLineEndings("\n").TrimEnd('\n').Replace('\n', '\r') + "\r");
        Send(data);
        FocusRemote();
    }

    public void Disconnect()
    {
        Abandon();
        StopRecording();
    }

    /// <summary>Corta la conexión, pero la consola conserva su texto y se puede volver a conectar.</summary>
    public void Abandon()
    {
        _connection?.Dispose();
        _connection = null;
    }

    /// <summary>Vuelve a conectar en la misma consola.</summary>
    public void Restart(SshConnector connector)
    {
        Abandon();
        _connector = connector;
        _ = RunAsync(_connection = new Connection());
    }

    /// <summary>Escribe un aviso propio en la consola.</summary>
    public void ShowNotice(string text)
    {
        // El programa que se ha quedado a medias pudo dejar la pantalla completa, el ratón u otros modos activados.
        if (_model.Terminal.Engine.IsAlternateBufferActive)
            _model.Feed("\e[?1049l");
        _model.Feed($"\e[!p\e[?1000l\e[?1002l\e[?1003l\e[?1006l\e[?2004l\r\n\e[33m{text}\e[0m\r\n");
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _style.Changed += ApplyStyle;
        ApplyStyle();
        if (_started)
            return;
        _started = true;
        _ = RunAsync(_connection = new Connection());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _style.Changed -= ApplyStyle;
    }

    private void ApplyStyle()
    {
        _terminal.FontSize = _style.FontSize;
        _model.UpdateDisplay();
    }

    private void Send(byte[] data) => _connection?.Outgoing.Writer.TryWrite(shell =>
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

        Func<Task>? action = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.Control | KeyModifiers.Shift, Key.C) => CopyAsync,
            (KeyModifiers.Control | KeyModifiers.Shift, Key.V) => _terminal.PasteFromClipboardAsync,
            (KeyModifiers.Control | KeyModifiers.Shift, Key.F) => Do(OpenSearch),
            (KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift), Key.OemPlus or Key.Add) => Do(() => _style.ChangeFontSize(1)),
            (KeyModifiers.Control, Key.OemMinus or Key.Subtract) => Do(() => _style.ChangeFontSize(-1)),
            (KeyModifiers.Control, Key.D0 or Key.NumPad0) => Do(() => _style.ChangeFontSize(null)),
            _ => null,
        };
        if (action is null)
            return;
        e.Handled = true;
        await action();

        static Func<Task> Do(Action action) => () =>
        {
            action();
            return Task.CompletedTask;
        };
    }

    private void OnTerminalWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control || e.Delta.Y == 0)
            return;
        e.Handled = true;
        _style.ChangeFontSize(Math.Sign(e.Delta.Y));
    }

    /// <summary>El terminal incluye los espacios que rellenan cada línea hasta el borde: aquí se quitan.</summary>
    private async Task CopyAsync()
    {
        var text = string.Join('\n', _terminal.SelectedText.ReplaceLineEndings("\n").Split('\n').Select(line => line.TrimEnd()));
        _model.ClearSelection();
        if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    // ---- Buscar ----

    public void OpenSearch()
    {
        _searchBar.IsVisible = true;
        _searchBox.Focus();
        _searchBox.SelectAll();
        Search();
    }

    private void CloseSearch()
    {
        _searchBar.IsVisible = false;
        _model.ClearSelection();
        _model.ScrollToPosition(1);
        FocusRemote();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            CloseSearch();
        else if (e.Key is Key.Enter or Key.F3)
            FindNext(forward: e.KeyModifiers == KeyModifiers.Shift);
        else
            return;
        e.Handled = true;
    }

    /// <summary>Empieza por la última, que es lo que se acaba de ver, y de ahí hacia atrás.</summary>
    private void Search()
    {
        var text = _searchBox.Text ?? "";
        if (_model.Search(text) > 1)
            _model.SelectPreviousSearchResult();
        ShowSearchResult();
    }

    private void FindNext(bool forward)
    {
        // Lo que haya llegado desde la búsqueda invalida sus resultados.
        if ((forward ? _model.SelectNextSearchResult() : _model.SelectPreviousSearchResult()) < 0)
            Search();
        else
            ShowSearchResult();
    }

    private void ShowSearchResult() => _searchResult.Text = string.IsNullOrEmpty(_searchBox.Text) ? ""
        : _model.SearchResultCount == 0 ? "No aparece"
        : $"{_model.CurrentSearchResultIndex + 1} de {_model.SearchResultCount}";

    // ---- Guardar ----

    /// <summary>Todo el texto que conserva la consola.</summary>
    public string GetText()
    {
        var text = new StringBuilder();
        var lines = _model.Terminal.Buffer.Lines;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i] is not { } line)
                continue;
            // Una línea larga ocupa varias filas: en el fichero es una sola.
            var continues = i + 1 < lines.Length && lines[i + 1]?.IsWrapped == true;
            text.Append(line.TranslateToString(trimRight: !continues));
            if (!continues)
                text.Append(Environment.NewLine);
        }

        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>Apunta en el fichero lo que salga en la consola desde ahora.</summary>
    public void StartRecording(Stream stream, string name)
    {
        StopRecording();
        _recording = (new StreamWriter(stream, new UTF8Encoding(false)), new TerminalText());
        _recordingText.Text = $"Grabando en {name}";
        _recordingBar.IsVisible = true;
    }

    public void StopRecording()
    {
        if (_recording is not var (writer, text))
            return;
        Write(text.Flush());
        _recording = null;
        try
        {
            writer.Dispose();
        }
        catch (IOException)
        {
            // Ya se ha avisado al fallar la escritura.
        }

        _recordingBar.IsVisible = false;
    }

    private void Record(ReadOnlySpan<byte> data)
    {
        if (_recording is { } recording)
            Write(recording.Text.Append(data));
    }

    private void Write(string text)
    {
        if (text.Length == 0 || _recording is not { } recording)
            return;
        try
        {
            recording.Writer.Write(text);
            recording.Writer.Flush();
        }
        catch (IOException ex)
        {
            _recordingText.Text = $"La grabación se ha parado: {ex.Message}";
            _recording = null;
        }
    }

    // ---- Conexión ----

    private async Task RunAsync(Connection connection)
    {
        SessionEnd end;
        try
        {
            using var client = await _connector.ConnectAsync(connection.Cancellation.Token);
            end = await Task.Run(() => RunShellAsync(client, connection));
        }
        catch (SessionException ex)
        {
            end = ex.End;
        }
        catch (Exception ex) when (SshConnector.IsExpected(ex))
        {
            end = new SessionEnd($"No se ha podido abrir la consola: {ex.Message}", Transient: SshConnector.IsNetworkProblem(ex));
        }

        if (_connection != connection)
            return;
        Abandon();
        Ended?.Invoke(end);
    }

    private async Task<SessionEnd> RunShellAsync(SshClient client, Connection connection)
    {
        var size = await Dispatcher.UIThread.InvokeAsync(() => (_model.Terminal.Cols, _model.Terminal.Rows));
        using var shell = client.CreateShellStream("xterm-256color", (uint)size.Cols, (uint)size.Rows, 0, 0, 64 * 1024);
        await using var stop = connection.Cancellation.Token.Register(shell.Dispose);
        // Si se corta de golpe, la lectura no termina por sí sola.
        var lost = false;
        client.ErrorOccurred += (_, _) =>
        {
            lost = true;
            _ = Task.Run(shell.Dispose);
        };
        var writer = SendOutgoingAsync(shell, connection);
        Dispatcher.UIThread.Post(() =>
        {
            if (_connection == connection)
                Connected?.Invoke();
        });

        var buffer = new byte[32 * 1024];
        int read;
        // Se espera a que el terminal lo procese antes de leer más, para no acumular salida sin límite.
        while ((read = shell.Read(buffer, 0, buffer.Length)) > 0)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_connection != connection)
                    return;
                _model.Feed(buffer, read);
                Record(buffer.AsSpan(0, read));
            }, DispatcherPriority.Background);
        }

        var closedByUser = !lost && client.IsConnected;
        connection.Outgoing.Writer.TryComplete();
        await writer;
        return closedByUser ? new SessionEnd(null) : new SessionEnd("Se ha cortado la conexión con el servidor.", Transient: true);
    }

    private static async Task SendOutgoingAsync(ShellStream shell, Connection connection)
    {
        try
        {
            await foreach (var send in connection.Outgoing.Reader.ReadAllAsync())
                send(shell);
        }
        catch (Exception ex) when (ex is SshException or IOException or ObjectDisposedException or SocketException)
        {
            // La lectura detecta el mismo corte e informa de él.
        }
    }

    private sealed class Connection : IDisposable
    {
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>Envíos en orden y fuera del hilo de la interfaz: SSH.NET bloquea si el servidor no lee.</summary>
        public Channel<Action<ShellStream>> Outgoing { get; } = Channel.CreateUnbounded<Action<ShellStream>>(new() { SingleReader = true });

        public void Dispose()
        {
            Outgoing.Writer.TryComplete();
            Cancellation.Cancel();
        }
    }
}
