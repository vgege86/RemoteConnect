using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Platform;

namespace RemoteConnect.Sessions;

public enum SessionState
{
    Connecting,
    Connected,
    Disconnected,
}

/// <summary>Pestaña con una sesión, o con el motivo por el que terminó y las opciones para continuar.</summary>
/// <param name="files">Muestra los ficheros del servidor SSH en lugar de su consola.</param>
/// <param name="services">Lo que necesitan las sesiones de la ventana que las contiene.</param>
public sealed class SessionTab(ConnectionProfile connection, bool files, SessionServices services) : INotifyPropertyChanged
{
    private IRemoteSession? _session;
    private string? _password;
    private GatewayAccount? _gateway;
    private SshTunnel? _tunnel;
    private CancellationTokenSource? _opening;

    /// <summary>Se ha tenido que preguntar algo al usuario: al reconectar habría que volver a hacerlo.</summary>
    private bool _askedUser;

    /// <summary>Intentos seguidos de recuperar una consola cortada.</summary>
    private int _retries;

    /// <summary>Espera antes de cada intento de reconectar; en total, unos diez minutos, lo que puede tardar en reiniciarse un servidor.</summary>
    private static readonly int[] RetrySeconds = [2, 5, 10, 15, 30, 30, 30, 60, 60, 60, 60, 60, 60, 60, 60];

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>La sesión terminó con normalidad o el usuario quiere cerrarla.</summary>
    public event Action<SessionTab>? CloseRequested;

    public event Action<SessionTab>? ReconnectRequested;

    public event Action<SessionTab>? EditRequested;

    public ConnectionProfile Connection { get; private set; } = connection;

    /// <summary>Muestra ficheros; al editar la conexión puede dejar de ser SSH.</summary>
    public bool ShowsFiles => files && Connection.Protocol == ConnectionProtocol.Ssh;

    /// <summary>Distingue varias consolas del mismo servidor, desde 1.</summary>
    public int Number { get; init; } = 1;

    public string Title => ShowsFiles ? $"{Connection.Name} · ficheros" : Number > 1 ? $"{Connection.Name} ({Number})" : Connection.Name;

    public string ToolTip => string.IsNullOrWhiteSpace(Connection.Description)
        ? Connection.Address
        : $"{Connection.Address}\n{Connection.Description}";

    public SessionView View => field ??= new SessionView(this);

    public SessionState State
    {
        get;
        private set
        {
            field = value;
            Notify();
            Notify(nameof(StateBrush));
            Notify(nameof(AcceptsCommands));
        }
    }

    /// <summary>Es una consola conectada.</summary>
    public bool AcceptsCommands => State == SessionState.Connected && Console is not null;

    /// <summary>La consola SSH, si es lo que muestra.</summary>
    internal SshSession? Console => _session as SshSession;

    /// <summary>Lo que muestra, para el registro de accesos.</summary>
    public string Kind => ShowsFiles ? "Ficheros" : Connection.Protocol.ToString().ToUpperInvariant();

    /// <summary>Ficheros del servidor que se están editando en este equipo.</summary>
    public IReadOnlyList<string> EditedFiles => (_session as SftpSession)?.EditedFiles ?? [];

    /// <summary>Rutas en este equipo de los que tienen cambios que no se han subido.</summary>
    public IReadOnlyList<string> UnsentEdits => (_session as SftpSession)?.UnsentEdits ?? [];

    public bool HasNativeFocus => _session?.HasNativeFocus == true;

    public bool HasNativePointer => _session?.HasNativePointer == true;

    public IBrush StateBrush => State switch
    {
        SessionState.Connected => Brushes.LimeGreen,
        SessionState.Connecting => Brushes.Orange,
        _ => Brushes.Gray,
    };

    /// <param name="password"><c>null</c> si no está guardada: la sesión la pide si el servidor la exige.</param>
    /// <param name="gateway">Cuenta para la puerta de enlace, si la conexión usa una.</param>
    public void Start(ConnectionProfile connection, string? password, GatewayAccount? gateway = null)
    {
        Stop();
        _askedUser = false;
        _password = password;
        _gateway = gateway;
        Connection = connection;
        Notify(nameof(Title));
        Notify(nameof(ToolTip));
        State = SessionState.Connecting;

        if (connection.TunnelId is null)
            StartSession(new Endpoint(connection.Host, connection.Port));
        else
            _ = StartThroughTunnelAsync();
    }

    private async Task StartThroughTunnelAsync()
    {
        var cancellation = _opening = new CancellationTokenSource();
        View.Body.Children.Add(new TextBlock
        {
            Text = "Abriendo el túnel SSH…", Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        try
        {
            var tunnel = await SshTunnel.OpenAsync(Connection, WatchQuestions(), cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                tunnel.Dispose();
                return;
            }

            UseTunnel(tunnel);
            View.Body.Children.Clear();
            StartSession(tunnel.LocalEndpoint);
        }
        catch (SessionException ex)
        {
            if (!cancellation.IsCancellationRequested)
                OnEnded(ex.End);
        }
    }

    private void UseTunnel(SshTunnel tunnel)
    {
        _tunnel = tunnel;
        // Sin esto, los clientes de RDP se quedarían un buen rato intentando reconectar.
        tunnel.Lost += reason => Dispatcher.UIThread.Post(() =>
        {
            if (_tunnel == tunnel)
                OnEnded(new SessionEnd(reason, Transient: true));
        });
    }

    private SessionServices WatchQuestions() => services with
    {
        AskSecret = (title, label) =>
        {
            _askedUser = true;
            return services.AskSecret(title, label);
        },
    };

    private SshConnector CreateConnector(Endpoint endpoint) => new(Connection, _password, WatchQuestions(), endpoint);

    private void StartSession(Endpoint endpoint)
    {
        IRemoteSession session = Connection.Protocol switch
        {
            ConnectionProtocol.Vnc => new VncSession(Connection, _password, services, endpoint),
            ConnectionProtocol.Ssh when files => new SftpSession(CreateConnector(endpoint), services.GetEditor),
            ConnectionProtocol.Ssh => new SshSession(CreateConnector(endpoint), services.Console),
            ConnectionProtocol.Web => new WebSession(Connection, _password, endpoint),
            _ => LocalSystem.CreateRdpSession(Connection with { Host = endpoint.Host, Port = endpoint.Port }, _password ?? "", _gateway),
        };
        session.Connected += () =>
        {
            _retries = 0;
            State = SessionState.Connected;
            Focus();
        };
        session.Ended += OnEnded;
        _session = session;
        View.Body.Children.Add(session.View);
    }

    public void Stop()
    {
        _opening?.Cancel();
        _opening = null;
        _retries = 0;
        if (_session is not null)
        {
            _session.Ended -= OnEnded;
            _session.Disconnect();
        }

        _session = null;
        _tunnel?.Dispose();
        _tunnel = null;
        View.Body.Children.Clear();
        State = SessionState.Disconnected;
    }

    public void Run(SavedCommand command) => (_session as SshSession)?.Run(command.Text);

    public void Focus()
    {
        if (_session?.View.CanTakeFocus() == true)
            _session.FocusRemote();
    }

    /// <summary>
    /// Solo las consolas, que conservan su texto, y si no hace falta preguntar nada: el usuario puede no estar delante.
    /// Un fallo que no sea de red no se reintenta, para no acabar bloqueando la cuenta.
    /// </summary>
    private bool CanRetry(SessionEnd end)
    {
        if (!end.Transient || Console is null || _askedUser || !services.ReconnectConsoles()
            || _retries >= RetrySeconds.Length || (State != SessionState.Connected && _retries == 0))
            return false;
        try
        {
            return Connection.TunnelId is null
                || services.GetTunnelPath(Connection).All(c => c.ProtectedPassword is not null || c.PrivateKeyPath.Length > 0);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private async Task RetryAsync(SshSession console)
    {
        var cancellation = _opening = new CancellationTokenSource();
        console.Abandon();
        _tunnel?.Dispose();
        _tunnel = null;
        var delay = TimeSpan.FromSeconds(RetrySeconds[_retries]);
        console.ShowNotice(_retries++ == 0
            ? $"[{DateTime.Now:t}] Se ha cortado la conexión. Reconectando en {delay.TotalSeconds} s…"
            : $"[{DateTime.Now:t}] Todavía no se puede. Otro intento en {delay.TotalSeconds} s…");
        State = SessionState.Connecting;
        try
        {
            await Task.Delay(delay, cancellation.Token);
            var endpoint = new Endpoint(Connection.Host, Connection.Port);
            if (Connection.TunnelId is not null)
            {
                var tunnel = await SshTunnel.OpenAsync(Connection, WatchQuestions(), cancellation.Token);
                if (cancellation.IsCancellationRequested)
                {
                    tunnel.Dispose();
                    return;
                }

                UseTunnel(tunnel);
                endpoint = tunnel.LocalEndpoint;
            }

            console.Restart(CreateConnector(endpoint));
        }
        catch (OperationCanceledException)
        {
            // Se ha cerrado la pestaña o se ha vuelto a conectar a mano.
        }
        catch (SessionException ex)
        {
            if (!cancellation.IsCancellationRequested)
                OnEnded(ex.End);
        }
    }

    private void OnEnded(SessionEnd end)
    {
        if (CanRetry(end))
        {
            _ = RetryAsync(Console!);
            return;
        }

        _retries = 0;
        if (end.Unreachable && _tunnel is { } tunnel)
        {
            end = end with
            {
                Message = $"{end.Message}\n\nComprueba que se puede llegar a {Connection.Address} desde el servidor SSH «{tunnel.LastGateway}».",
            };
        }

        // FreeRDP no distingue si lo que falla es la puerta de enlace o el equipo.
        if (end.Message is not null && Connection.UsesGateway && State != SessionState.Connected)
        {
            end = end with
            {
                Message = $"{end.Message}\n\nLa conexión pasa por la puerta de enlace «{Connection.GatewayHost}»: comprueba también su dirección, su puerto y su cuenta.",
            };
        }

        Stop();
        if (end.Message is null)
            CloseRequested?.Invoke(this);
        else
            View.Body.Children.Add(BuildMessage(end));
    }

    private StackPanel BuildMessage(SessionEnd end)
    {
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        if (end.Remedy is { } remedy)
        {
            AddButton(remedy.Label, () =>
            {
                try
                {
                    remedy.Run();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    OnEnded(new SessionEnd($"No se ha podido guardar el cambio: {ex.Message}"));
                    return;
                }

                Start(Connection, _password, _gateway);
            });
        }
        else
        {
            AddButton("Reconectar", () => ReconnectRequested?.Invoke(this));
            AddButton("Editar conexión", () => EditRequested?.Invoke(this));
        }

        AddButton("Cerrar", () => CloseRequested?.Invoke(this));

        return new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 560,
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = Title, FontSize = 20, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
                },
                new SelectableTextBlock
                {
                    Text = end.Message, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                },
                buttons,
            },
        };

        void AddButton(string text, Action action)
        {
            var button = new Button
            {
                Content = text, Margin = new(4), Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(64, 64, 64)),
            };
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
        }
    }

    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}
