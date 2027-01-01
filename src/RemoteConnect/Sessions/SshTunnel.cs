using System.Net.Sockets;
using RemoteConnect.Core;
using Renci.SshNet;

namespace RemoteConnect.Sessions;

/// <summary>Dónde conectar realmente.</summary>
public sealed record Endpoint(string Host, int Port);

/// <summary>
/// Camino hasta un equipo a través de uno o varios servidores SSH. Escucha en una dirección local, que solo
/// alcanzan los programas de este equipo, y reenvía al destino.
/// </summary>
internal sealed class SshTunnel : IDisposable
{
    private static readonly TimeSpan BindRetryTime = TimeSpan.FromSeconds(3);

    private readonly Stack<IDisposable> _resources = new();
    private volatile bool _disposed;

    private SshTunnel()
    {
    }

    /// <summary>Dirección local que lleva al destino.</summary>
    public Endpoint LocalEndpoint { get; private set; } = new("", 0);

    /// <summary>Se ha cortado la conexión con un servidor SSH, con el motivo. Llega en un hilo de red.</summary>
    public event Action<string>? Lost;

    /// <summary>Servidor SSH desde el que se llega al equipo.</summary>
    public string LastGateway { get; private set; } = "";

    /// <exception cref="SessionException">No se ha podido abrir o el usuario ha cancelado.</exception>
    public static async Task<SshTunnel> OpenAsync(ConnectionProfile connection, SessionServices services, CancellationToken cancellation)
    {
        var tunnel = new SshTunnel();
        try
        {
            var path = services.GetTunnelPath(connection);
            tunnel.LocalEndpoint = new Endpoint(path[0].Host, path[0].Port);
            for (var i = 0; i < path.Count; i++)
            {
                var next = i + 1 < path.Count ? path[i + 1] : connection;
                await tunnel.AddHopAsync(path[i], next, services, cancellation);
            }

            return tunnel;
        }
        catch (InvalidDataException ex)
        {
            tunnel.Dispose();
            throw new SessionException(new SessionEnd(ex.Message));
        }
        catch (SessionException)
        {
            tunnel.Dispose();
            throw;
        }
    }

    /// <summary>Cierra en segundo plano: despedirse de un servidor que no responde tarda.</summary>
    public void Dispose()
    {
        _disposed = true;
        Task.Run(CloseAll);
    }

    private void CloseAll()
    {
        while (_resources.TryPop(out var resource))
        {
            try
            {
                resource.Dispose();
            }
            catch (Exception ex) when (SshConnector.IsExpected(ex))
            {
                // Ya estaba cortado.
            }
        }
    }

    private async Task AddHopAsync(ConnectionProfile gateway, ConnectionProfile next, SessionServices services, CancellationToken cancellation)
    {
        try
        {
            var (accepted, password) = await services.GetPassword(gateway);
            if (!accepted)
                throw new SessionException(new SessionEnd(null));

            var client = await new SshConnector(gateway, password, services, LocalEndpoint).ConnectAsync(cancellation);
            _resources.Push(client);
            LastGateway = gateway.Name;
            client.ErrorOccurred += (_, _) =>
            {
                if (!_disposed)
                    Lost?.Invoke($"Se ha cortado el túnel SSH «{gateway.Name}».");
            };
            LocalEndpoint = await Task.Run(() => ForwardAsync(client, next, cancellation), cancellation);
        }
        catch (SessionException ex) when (ex.End.Message is { } message)
        {
            throw new SessionException(ex.End with { Message = $"Túnel SSH «{gateway.Name}»\n\n{message}" });
        }
        catch (Exception ex) when (SshConnector.IsExpected(ex))
        {
            throw new SessionException(new SessionEnd($"No se ha podido abrir el túnel SSH «{gateway.Name}»: {ex.Message}"));
        }
    }

    private async Task<Endpoint> ForwardAsync(SshClient client, ConnectionProfile next, CancellationToken cancellation)
    {
        // Los clientes de RDP recuerdan el certificado por dirección, y los navegadores, además, la sesión: necesitan que
        // sea siempre la misma y distinta de las demás.
        var (host, port) = next.Protocol is ConnectionProtocol.Rdp or ConnectionProtocol.Web ? LocalTunnelAddress.For(next) : ("127.0.0.1", 0);
        var deadline = DateTime.UtcNow + BindRetryTime;
        while (true)
        {
            var forward = new ForwardedPortLocal(host, (uint)port, next.Host, (uint)next.Port);
            client.AddForwardedPort(forward);
            try
            {
                forward.Start();
                _resources.Push(forward);
                return new Endpoint(host, (int)forward.BoundPort);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && DateTime.UtcNow < deadline)
            {
                // Al reconectar, el túnel anterior puede estar cerrándose todavía.
                client.RemoveForwardedPort(forward);
                forward.Dispose();
                await Task.Delay(200, cancellation);
            }
        }
    }
}
