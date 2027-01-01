using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Sessions;

namespace RemoteConnect.Platform;

internal static class LocalSystem
{
    /// <summary>En Linux se puede compartir cualquier carpeta, no solo unidades.</summary>
    public const bool CanShareAnyFolder = true;

    public const string AllDrivesLabel = "Todo el equipo";

    private static readonly string[] RemovableRoots = ["/media/", "/run/media/", "/mnt/"];

    public static ISecretProtector CreateProtector(string dataFolder) =>
        new KeyFileProtector(Path.Combine(dataFolder, "key"));

    public static RdpSession CreateRdpSession(ConnectionProfile connection, string password, GatewayAccount? gateway = null) =>
        new FreeRdpSession(connection, password, gateway);

    /// <summary>
    /// Si una sesión tiene el foco de X11, el gestor de ventanas no se lo quita al abrir un diálogo: se toma a mano
    /// una vez que la ventana está en pantalla.
    /// </summary>
    public static void TakeKeyboardFocus(Window window) => DispatcherTimer.RunOnce(() =>
    {
        if (!window.IsVisible || window.TryGetPlatformHandle() is not { } handle)
            return;
        using var x11 = new X11();
        x11.Focus(handle.Handle);
    }, TimeSpan.FromMilliseconds(100));

    /// <summary>Tiempo sin tocar el teclado ni el ratón del equipo; <c>null</c> si no se puede saber.</summary>
    public static TimeSpan? GetIdleTime()
    {
        using var x11 = new X11();
        return x11.GetIdleTime();
    }

    public static ForeignCollection ReadPuttySessions() => PuttySessions.ReadFolder(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".putty", "sessions"));

    /// <param name="editor">Programa; vacío para el editor de texto del sistema.</param>
    /// <exception cref="IOException">No se ha podido abrir.</exception>
    public static void OpenInEditor(string editor, string path)
    {
        if (editor.Length > 0)
        {
            Launch(editor, path);
            return;
        }

        // Siempre el editor de texto, diga lo que diga el nombre del fichero: viene de un servidor y podría ser un programa.
        try
        {
            using var query = Process.Start(new ProcessStartInfo("xdg-mime", ["query", "default", "text/plain"]) { RedirectStandardOutput = true })!;
            var application = query.StandardOutput.ReadToEnd().Trim();
            query.WaitForExit();
            if (application.Length > 0)
            {
                Launch("gtk-launch", application, path);
                return;
            }
        }
        catch (Win32Exception)
        {
            // Sin escritorio.
        }

        throw new IOException("No se sabe qué editor de texto usar. Elige uno en «Opciones…».");
    }

    /// <summary>Avisa aunque la ventana no esté a la vista.</summary>
    public static void Notify(Window window, string title, string message)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("notify-send", ["--app-name=RemoteConnect", "--", title, message]));
        }
        catch (Win32Exception)
        {
            // No está instalado: queda el aviso de la barra.
        }
    }

    private static void Launch(string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments));
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"No se ha podido abrir el editor «{program}»: {ex.Message}", ex);
        }
    }

    /// <summary>Carpeta personal y discos montados.</summary>
    public static IEnumerable<string> GetShareableFolders()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (RemovableRoots.Any(r => drive.Name.StartsWith(r, StringComparison.Ordinal)))
                yield return drive.Name;
        }
    }
}
