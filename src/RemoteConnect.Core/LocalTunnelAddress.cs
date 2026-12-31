using System.Security.Cryptography;
using System.Text;

namespace RemoteConnect.Core;

/// <summary>Dirección local en la que escucha el túnel de una conexión.</summary>
public static class LocalTunnelAddress
{
    private const int FirstPort = 20_000;
    private const int PortCount = 12_000;

    /// <summary>
    /// Siempre la misma para el mismo destino y distinta entre conexiones, dentro de 127.0.0.0/8 y por debajo de los
    /// puertos que reparte el sistema.
    /// </summary>
    public static (string Host, int Port) For(ConnectionProfile connection)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{connection.Id}|{connection.Host.ToLowerInvariant()}|{connection.Port}"));
        return ($"127.{1 + hash[0] % 254}.{hash[1]}.{1 + hash[2] % 254}", FirstPort + BitConverter.ToUInt16(hash, 3) % PortCount);
    }
}
