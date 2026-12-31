using Avalonia.Controls;

namespace RemoteConnect.Sessions;

/// <param name="Message">Qué ha pasado, o <c>null</c> si la sesión terminó con normalidad.</param>
/// <param name="Remedy">Lo que puede hacer el usuario para que el siguiente intento funcione.</param>
public sealed record SessionEnd(string? Message, SessionRemedy? Remedy = null);

/// <summary>Acción que se ofrece como botón; después de ejecutarla se vuelve a conectar.</summary>
public sealed record SessionRemedy(string Label, Action Run);

/// <summary>Sesión con un equipo remoto. Conecta al mostrarse; los eventos llegan en el hilo de la interfaz.</summary>
public interface IRemoteSession
{
    event Action? Connected;

    /// <summary>Se produce como mucho una vez.</summary>
    event Action<SessionEnd>? Ended;

    Control View { get; }

    /// <summary>Da el foco del teclado al equipo remoto.</summary>
    void FocusRemote();

    /// <summary>
    /// Desconecta ya. Al salir de la aplicación no basta con quitar el control: el proceso puede terminar antes de
    /// que se destruya.
    /// </summary>
    void Disconnect();
}

internal static class SessionFocus
{
    /// <summary>Con un diálogo abierto (una contraseña, por ejemplo) la sesión no debe quitarle el teclado.</summary>
    public static bool CanTakeFocus(this Control session) =>
        TopLevel.GetTopLevel(session) is Window { OwnedWindows.Count: 0 };
}

/// <summary>
/// Cliente RDP del sistema incrustado como control nativo. No sobrevive a salir de la
/// ventana, así que para ocultar una sesión sin cerrarla hay que usar <c>IsVisible</c>.
/// </summary>
public abstract class RdpSession : NativeControlHost, IRemoteSession
{
    public event Action? Connected;

    public event Action<SessionEnd>? Ended;

    public Control View => this;

    protected bool HasEnded { get; private set; }

    public abstract void FocusRemote();

    public abstract void Disconnect();

    protected void RaiseConnected() => Connected?.Invoke();

    protected void RaiseEnded(SessionEnd end)
    {
        if (HasEnded)
            return;
        HasEnded = true;
        Ended?.Invoke(end);
    }
}
