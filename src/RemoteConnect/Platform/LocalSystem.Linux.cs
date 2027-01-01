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
