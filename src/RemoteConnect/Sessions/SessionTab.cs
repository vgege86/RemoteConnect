using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
public sealed class SessionTab(ConnectionProfile connection) : INotifyPropertyChanged
{
    private RdpSession? _session;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>La sesión terminó con normalidad o el usuario quiere cerrarla.</summary>
    public event Action<SessionTab>? CloseRequested;

    public event Action<SessionTab>? ReconnectRequested;

    public event Action<SessionTab>? EditRequested;

    public ConnectionProfile Connection { get; private set; } = connection;

    public string Title => Connection.Name;

    public string ToolTip => string.IsNullOrWhiteSpace(Connection.Description)
        ? Connection.Address
        : $"{Connection.Address}\n{Connection.Description}";

    public Panel View { get; } = new() { Background = Brushes.Black, IsVisible = false };

    public SessionState State
    {
        get;
        private set
        {
            field = value;
            Notify();
            Notify(nameof(StateBrush));
        }
    }

    public IBrush StateBrush => State switch
    {
        SessionState.Connected => Brushes.LimeGreen,
        SessionState.Connecting => Brushes.Orange,
        _ => Brushes.Gray,
    };

    public void Start(ConnectionProfile connection, string password)
    {
        Stop();
        Connection = connection;
        Notify(nameof(Title));
        Notify(nameof(ToolTip));
        State = SessionState.Connecting;

        var session = LocalSystem.CreateSession(connection, password);
        session.Connected += () => State = SessionState.Connected;
        session.Ended += OnEnded;
        _session = session;
        View.Children.Add(session);
    }

    public void Stop()
    {
        if (_session is not null)
        {
            _session.Ended -= OnEnded;
            _session.Disconnect();
        }

        _session = null;
        View.Children.Clear();
        State = SessionState.Disconnected;
    }

    public void Focus() => _session?.FocusRemote();

    private void OnEnded(SessionEnd end)
    {
        Stop();
        if (end.Message is null)
            CloseRequested?.Invoke(this);
        else
            View.Children.Add(BuildMessage(end));
    }

    private StackPanel BuildMessage(SessionEnd end)
    {
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        if (end.TrustCertificate is { } trust)
        {
            AddButton("Confiar en el nuevo certificado", () =>
            {
                trust();
                ReconnectRequested?.Invoke(this);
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
