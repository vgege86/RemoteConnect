using Avalonia.Controls;

namespace RemoteConnect.Sessions;

/// <param name="Message">Qué ha pasado, o <c>null</c> si la sesión terminó con normalidad.</param>
/// <param name="TrustCertificate">Si el certificado del servidor ha cambiado, acción que acepta el nuevo.</param>
public sealed record SessionEnd(string? Message, Action? TrustCertificate = null);

/// <summary>
/// Cliente RDP del sistema incrustado como control nativo. Conecta al mostrarse y no sobrevive a salir de la
/// ventana, así que para ocultar una sesión sin cerrarla hay que usar <c>IsVisible</c>.
/// </summary>
public abstract class RdpSession : NativeControlHost
{
    public event Action? Connected;

    /// <summary>Se produce como mucho una vez, en el hilo de la interfaz.</summary>
    public event Action<SessionEnd>? Ended;

    protected bool HasEnded { get; private set; }

    /// <summary>Da el foco del teclado al equipo remoto.</summary>
    public abstract void FocusRemote();

    /// <summary>
    /// Desconecta ya. Al salir de la aplicación no basta con quitar el control: el proceso puede terminar antes de
    /// que se destruya.
    /// </summary>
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
