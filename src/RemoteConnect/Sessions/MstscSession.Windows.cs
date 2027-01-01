using System.Runtime.InteropServices;
using Avalonia.Platform;
using Avalonia.Threading;
using RemoteConnect.Core;
using RoyalApps.Community.Rdp.WinForms;
using RoyalApps.Community.Rdp.WinForms.Configuration;
using RoyalApps.Community.Rdp.WinForms.Configuration.Connection;
using RoyalApps.Community.Rdp.WinForms.Configuration.Display;
using RoyalApps.Community.Rdp.WinForms.Configuration.Performance;
using RoyalApps.Community.Rdp.WinForms.Controls.Events;

namespace RemoteConnect.Sessions;

/// <summary>Sesión con el control ActiveX de Escritorio remoto de Windows, el mismo que usa <c>mstsc.exe</c>.</summary>
internal sealed partial class MstscSession : RdpSession
{
    /// <summary>Uno por segundo: el primer inicio de sesión de un usuario puede tardar bastante.</summary>
    private const int MaxResizeAttempts = 30;

    private readonly ConnectionProfile _connection;
    private readonly string _password;
    private readonly GatewayAccount? _gateway;
    private readonly DispatcherTimer _resizeRetry;
    private RdpControl? _control;
    private int _resizeAttempts;

    public MstscSession(ConnectionProfile connection, string password, GatewayAccount? gateway)
    {
        _connection = connection;
        _password = password;
        _gateway = gateway;
        _resizeRetry = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnResizeRetry);
        _resizeRetry.Stop();
    }

    public override void FocusRemote() => _control?.FocusRdpClient();

    public override bool HasNativeFocus => _control is { IsHandleCreated: true } control
        && GetFocus() is var focused && (focused == control.Handle || IsChild(control.Handle, focused));

    public override bool HasNativePointer => _control is { IsHandleCreated: true, Visible: true } control
        && control.RectangleToScreen(control.ClientRectangle).Contains(System.Windows.Forms.Cursor.Position);

    [LibraryImport("user32.dll")]
    private static partial nint GetFocus();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsChild(nint parent, nint window);

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        // La interfaz es de Avalonia: Windows Forms no debe cambiar el contexto de sincronización.
        System.Windows.Forms.WindowsFormsSynchronizationContext.AutoInstall = false;

        var control = new RdpControl();
        Configure(control.RdpConfiguration);
        control.OnConnected += (_, _) => RaiseConnected();
        control.OnDisconnected += OnDisconnected;
        control.BeforeRemoteDesktopSizeChanged += OnResizing;
        _control = control;

        if (!IsEffectivelyVisible && GetExpectedSize() is { Width: > 0, Height: > 0 } size)
            control.Size = new System.Drawing.Size(size.Width, size.Height);

        // El tamaño definitivo se conoce después de colocar el control en la ventana.
        Dispatcher.UIThread.Post(Connect, DispatcherPriority.Background);
        return new PlatformHandle(control.Handle, "HWND");
    }

    public override void Disconnect()
    {
        _resizeRetry.Stop();
        if (_control is null)
            return;
        _control.OnDisconnected -= OnDisconnected;
        _control.Disconnect();
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Disconnect();
        if (_control is null)
            return;
        _control.Dispose();
        _control = null;
    }

    private void Connect()
    {
        try
        {
            _control?.Connect();
        }
        catch (Exception ex)
        {
            RaiseEnded(new SessionEnd($"No se ha podido iniciar la conexión: {ex.Message}"));
        }
    }

    private void Configure(RdpClientConfiguration configuration)
    {
        configuration.Server = _connection.Host;
        configuration.Port = _connection.Port;

        configuration.Credentials.Username = _connection.UserName;
        configuration.Credentials.Password = new SensitiveString(_password);
        configuration.Credentials.NetworkLevelAuthentication = true;
        configuration.Security.AuthenticationLevel = _connection.VerifyServer
            ? AuthenticationLevel.PromptIfAuthenticationFails
            : AuthenticationLevel.NoAuthenticationOfServer;

        if (_gateway is not null)
        {
            // El dominio va en el propio usuario, como en el equipo.
            configuration.Gateway.GatewayUsageMethod = GatewayUsageMethod.Always;
            configuration.Gateway.GatewayProfileUsageMethod = GatewayProfileUsageMethod.Explicit;
            configuration.Gateway.GatewayCredsSource = GatewayCredentialSource.UsernameAndPassword;
            configuration.Gateway.GatewayUserSelectedCredsSource = GatewayCredentialSource.UsernameAndPassword;
            configuration.Gateway.GatewayHostname = _connection.GatewayPort == ConnectionProfile.DefaultGatewayPort
                ? _connection.GatewayHost : $"{_connection.GatewayHost}:{_connection.GatewayPort}";
            configuration.Gateway.GatewayUsername = _gateway.UserName;
            configuration.Gateway.GatewayPassword = new SensitiveString(_gateway.Password);
        }
        else
        {
            // También significa «sin puerta de enlace», pero la librería carga igualmente la capa (MsRdpEx) que necesita
            // para ellas. Si se cargara después de haber usado el control sin ella, no se podría abrir ninguna sesión más.
            configuration.Gateway.GatewayUsageMethod = GatewayUsageMethod.BypassLocalAddresses;
        }

        configuration.Connection.EnableAutoReconnect = true;
        configuration.Connection.MaxReconnectAttempts = 20;
        configuration.Performance.NetworkConnectionType = NetworkConnectionType.Automatic;
        configuration.Performance.BitmapCaching = true;

        configuration.Input.GrabFocusOnConnect = IsEffectivelyVisible;
        configuration.Input.AcceleratorPassthrough = true;
        configuration.Input.EnableWindowsKey = true;
        configuration.Input.KeyboardHookMode = _connection.SendWindowsKeys;

        if (_connection.ResolutionMode == ResolutionMode.Adaptive)
        {
            configuration.Display.ResizeBehavior = ResizeBehavior.UpdateDesktopSize;
        }
        else
        {
            configuration.Display.ResizeBehavior = ResizeBehavior.SmartSizing;
            configuration.Display.DesktopWidth = _connection.FixedWidth;
            configuration.Display.DesktopHeight = _connection.FixedHeight;
        }

        configuration.Redirection.RedirectClipboard = _connection.ShareClipboard;
        configuration.Redirection.RedirectPrinters = _connection.SharePrinters;
        var letters = string.Concat(_connection.SharedFolders
            .Where(f => f is [_, ':'] or [_, ':', '\\'] && char.IsAsciiLetter(f[0]))
            .Select(f => f[0]));
        // Las letras solo filtran cuando la redirección está activa; sin ninguna no se comparte nada.
        configuration.Redirection.RedirectDrives =
            _connection.DriveSharing == DriveSharing.All || (_connection.DriveSharing == DriveSharing.Selected && letters.Length > 0);
        if (_connection.DriveSharing == DriveSharing.Selected)
            configuration.Redirection.RedirectDriveLetters = letters;
    }

    /// <summary>
    /// El servidor puede rechazar el cambio mientras termina de iniciar sesión: se reintenta y, si no lo admite
    /// (anterior a Windows 8.1 / 2012 R2), se reconecta con el tamaño nuevo.
    /// </summary>
    private void OnResizing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_control is not { RdpConfiguration.Display.ResizeBehavior: ResizeBehavior.UpdateDesktopSize } control)
            return;
        e.Cancel = true;
        _resizeRetry.Stop();
        _resizeAttempts = 0;
        if (!control.UpdateClientSize())
            _resizeRetry.Start();
    }

    private void OnResizeRetry(object? sender, EventArgs e)
    {
        if (_control is not { RdpClient: { } client } control || HasEnded)
        {
            _resizeRetry.Stop();
            return;
        }

        var size = control.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
            return;

        try
        {
            var scale = (uint)Math.Clamp(control.DeviceDpi * 100 / 96, 100, 500);
            var deviceScale = scale switch { <= 100 => 100u, < 200 => 140u, _ => 180u };
            client.UpdateSessionDisplaySettings((uint)size.Width, (uint)size.Height, 0, 0, 0, scale, deviceScale);
            _resizeRetry.Stop();
        }
        catch (Exception) when (++_resizeAttempts < MaxResizeAttempts)
        {
            // Se vuelve a intentar en el siguiente tick.
        }
        catch (Exception)
        {
            _resizeRetry.Stop();
            control.SetResizeBehavior(ResizeBehavior.SmartReconnect);
            // Conexión completa: IRdpClient.Reconnect puede acabar en un corte (4360) que la librería solo
            // recupera cuando la inicia ella.
            Connect();
        }
    }

    private void OnDisconnected(object? sender, DisconnectedEventArgs e)
    {
        var end = new SessionEnd(Describe(e), Unreachable: e.DisconnectCode is 260 or 264 or 516 or 2308);
        // El control no se puede destruir dentro de su propio evento.
        Dispatcher.UIThread.Post(() => RaiseEnded(end));
    }

    private static string? Describe(DisconnectedEventArgs e) => (e.DisconnectCode, e.ExtendedDisconnectReasonCode) switch
    {
        (_, 3) => "El servidor ha cerrado la sesión por inactividad.",
        (_, 4) => "El servidor ha agotado el tiempo de inicio de sesión.",
        (_, 5) => "Otra conexión ha ocupado esta sesión.",
        (_, 7) => "El servidor ha rechazado la conexión.",
        (_, 9) => "El usuario no tiene permiso para conectarse por Escritorio remoto.",
        (1 or 2, _) or (_, 11 or 12) => null,
        (3, _) => "El servidor ha cerrado la sesión.",
        _ when string.IsNullOrWhiteSpace(e.Description) => $"La conexión se ha cerrado de forma inesperada (código {e.DisconnectCode}).",
        _ => $"{e.Description} (código {e.DisconnectCode})",
    };
}
