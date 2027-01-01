using System.Net.Sockets;
using RemoteConnect.Core;

namespace RemoteConnect.Sessions;

/// <param name="HostKeys">Servidores SSH conocidos.</param>
/// <param name="AskSecret">Pide un dato secreto, con título y etiqueta; <c>null</c> si se cancela. Solo en el hilo de la interfaz.</param>
/// <param name="GetPassword">Contraseña guardada o, si hace falta, preguntada; <c>Accepted</c> es falso si se cancela.</param>
/// <param name="GetTunnelPath">Véase <see cref="ConnectionStore.GetTunnelPath"/>.</param>
public sealed record SessionServices(
    HostKeyStore HostKeys,
    Func<string, string, Task<string?>> AskSecret,
    Func<ConnectionProfile, Task<(bool Accepted, string? Password)>> GetPassword,
    Func<ConnectionProfile, IReadOnlyList<ConnectionProfile>> GetTunnelPath)
{
    /// <summary>Letra y colores de las consolas.</summary>
    public ConsoleStyle Console { get; init; } = new();

    /// <summary>Si hay que volver a abrir las consolas que se corten.</summary>
    public Func<bool> ReconnectConsoles { get; init; } = () => false;

    /// <summary>Programa con el que editar los ficheros de los servidores; vacío para el del sistema.</summary>
    public Func<string> GetEditor { get; init; } = () => "";

    public static string Describe(SocketException exception, ConnectionProfile connection) => exception.SocketErrorCode switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
            $"No se encuentra el equipo «{connection.Host}». Comprueba el nombre y la red.",
        SocketError.ConnectionRefused => $"El equipo ha rechazado la conexión en el puerto {connection.Port}. Comprueba que el servicio está en marcha.",
        SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable => TimedOut(connection),
        _ => $"Error de red: {exception.Message}",
    };

    public static string TimedOut(ConnectionProfile connection) => $"No se puede llegar a {connection.Address}. Comprueba la red y el cortafuegos.";
}
