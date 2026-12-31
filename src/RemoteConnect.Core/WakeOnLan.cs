using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RemoteConnect.Core;

/// <summary>Enciende equipos de la red local que lo admiten.</summary>
public static class WakeOnLan
{
    private const int MacLength = 6;
    private const int Port = 9;

    /// <summary>Dirección MAC escrita con <c>:</c>, <c>-</c>, puntos o sin separadores; <c>null</c> si no es válida.</summary>
    public static byte[]? ParseMac(string text)
    {
        var digits = string.Concat(text.Where(c => c is not (':' or '-' or '.' or ' ')));
        return digits.Length == MacLength * 2 && digits.All(char.IsAsciiHexDigit) ? Convert.FromHexString(digits) : null;
    }

    public static byte[] BuildPacket(byte[] mac) => [.. Enumerable.Repeat((byte)0xFF, MacLength), .. Enumerable.Repeat(mac, 16).SelectMany(m => m)];

    /// <summary>Envía la señal por todas las redes a las que está conectado este equipo.</summary>
    /// <exception cref="IOException">No se ha podido enviar por ninguna.</exception>
    public static async Task SendAsync(byte[] mac)
    {
        var packet = BuildPacket(mac);
        Exception? failure = null;
        var sent = false;
        foreach (var address in GetLocalAddresses())
        {
            try
            {
                // Sin elegir la dirección de origen, solo saldría por la red principal.
                using var client = new UdpClient(new IPEndPoint(address.Address, 0)) { EnableBroadcast = true };
                await client.SendAsync(packet, new IPEndPoint(IPAddress.Broadcast, Port));
                await client.SendAsync(packet, new IPEndPoint(GetBroadcast(address.Address, address.IPv4Mask), Port));
                sent = true;
            }
            catch (SocketException ex)
            {
                failure = ex;
            }
        }

        if (!sent)
            throw new IOException(failure?.Message ?? "Este equipo no está conectado a ninguna red.", failure);
    }

    internal static IPAddress GetBroadcast(IPAddress address, IPAddress mask) =>
        new([.. address.GetAddressBytes().Zip(mask.GetAddressBytes(), (a, m) => (byte)(a | ~m))]);

    private static IEnumerable<UnicastIPAddressInformation> GetLocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
}
