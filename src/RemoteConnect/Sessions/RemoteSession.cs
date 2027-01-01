using Avalonia.Controls;
using Avalonia.VisualTree;

namespace RemoteConnect.Sessions;

/// <param name="Message">Qué ha pasado, o <c>null</c> si la sesión terminó con normalidad.</param>
/// <param name="Remedy">Lo que puede hacer el usuario para que el siguiente intento funcione.</param>
/// <param name="Unreachable">No se ha llegado a hablar con el equipo; con un túnel, la causa puede estar en él.</param>
/// <param name="Transient">Es un fallo de la red, que puede arreglarse solo.</param>
public sealed record SessionEnd(string? Message, SessionRemedy? Remedy = null, bool Unreachable = false, bool Transient = false);

/// <summary>La sesión no ha llegado a empezar.</summary>
public sealed class SessionException(SessionEnd end) : Exception(end.Message)
{
    public SessionEnd End { get; } = end;
}

/// <summary>Acción que se ofrece como botón; después de ejecutarla se vuelve a conectar.</summary>
public sealed record SessionRemedy(string Label, Action Run);

/// <summary>Sesión con un equipo remoto. Conecta al añadirse a la ventana, aunque esté oculta; los eventos llegan en el hilo de la interfaz.</summary>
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

    /// <summary>
    /// El usuario ha pulsado en la ventana nativa de la sesión, que tiene el teclado sin que Avalonia lo sepa. En Linux no
    /// pasa: mientras la sesión no es la activa, los clics llegan a Avalonia.
    /// </summary>
    bool HasNativeFocus => false;

    /// <summary>El ratón está encima de su ventana nativa.</summary>
    bool HasNativePointer => false;
}

internal static class SessionFocus
{
    /// <summary>Una sesión en otra pestaña o en otra parte de la pantalla dividida, o con un diálogo abierto (una contraseña, por ejemplo), no debe quitar el teclado.</summary>
    public static bool CanTakeFocus(this Control session) =>
        session.IsEffectivelyVisible && session.FindAncestorOfType<SessionView>() is null or { IsActive: true }
        && TopLevel.GetTopLevel(session) is Window { OwnedWindows.Count: 0 };
}

/// <summary>
/// Cliente RDP del sistema incrustado como control nativo. No sobrevive a estar fuera de una ventana: para ocultar una
/// sesión sin cerrarla hay que usar <c>IsVisible</c>, y para llevarla a otra ventana, hacerlo sin soltar el hilo de la interfaz.
/// </summary>
public abstract class RdpSession : NativeControlHost, IRemoteSession
{
    public event Action? Connected;

    public event Action<SessionEnd>? Ended;

    public Control View => this;

    protected bool HasEnded { get; private set; }

    public abstract void FocusRemote();

    public abstract void Disconnect();

    public virtual bool HasNativeFocus => false;

    public virtual bool HasNativePointer => false;

    /// <summary>
    /// Píxeles que ocupará al mostrarse. Un control oculto no tiene tamaño: se usa el del contenedor de las pestañas.
    /// </summary>
    protected (int Width, int Height) GetExpectedSize()
    {
        var container = this.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c.IsEffectivelyVisible);
        var size = (container?.Bounds.Size ?? default) * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        return ((int)size.Width, (int)size.Height);
    }

    protected void RaiseConnected() => Connected?.Invoke();

    protected void RaiseEnded(SessionEnd end)
    {
        if (HasEnded)
            return;
        HasEnded = true;
        Ended?.Invoke(end);
    }
}
