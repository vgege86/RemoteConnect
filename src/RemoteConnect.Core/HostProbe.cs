using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RemoteConnect.Core;

public enum HostStatus
{
    /// <summary>No se puede saber sin molestar al servidor.</summary>
    Unknown,
    Online,
    Offline,
}

/// <summary>Mira si un equipo responde, sin iniciar sesión en él.</summary>
public static class HostProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// RDP y las webs se comprueban en su puerto: Windows, por ejemplo, no suele contestar al ping. Con SSH y VNC solo se hace ping: los
    /// servidores apuntan cada conexión sin terminar como un intento fallido y pueden acabar bloqueando este equipo.
    /// </summary>
    public static async Task<HostStatus> CheckAsync(ConnectionProfile connection)
    {
        // Lo que hay tras un túnel o una puerta de enlace no se ve desde aquí.
        if (connection.TunnelId is not null || connection.UsesGateway)
            return HostStatus.Unknown;
        if (connection.Protocol is ConnectionProtocol.Rdp or ConnectionProtocol.Web)
            return await CanConnectAsync(connection.Host, connection.Port) ? HostStatus.Online : HostStatus.Offline;
        // Muchos cortafuegos descartan el ping: que no conteste no significa que esté apagado.
        return await AnswersPingAsync(connection.Host) ? HostStatus.Online : HostStatus.Unknown;
    }

    private static async Task<bool> CanConnectAsync(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cancellation = new CancellationTokenSource(Timeout);
            await client.ConnectAsync(host, port, cancellation.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<bool> AnswersPingAsync(string host)
    {
        try
        {
            using var ping = new Ping();
            return (await ping.SendPingAsync(host, (int)Timeout.TotalMilliseconds)).Status == IPStatus.Success;
        }
        catch (Exception ex) when (ex is PingException or SocketException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
