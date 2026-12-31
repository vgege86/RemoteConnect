using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace RemoteConnect.Core.Vnc;

/// <param name="Pixels">BGRA; transparente fuera de la máscara. Vacío si el puntero está oculto.</param>
public sealed record RfbCursor(int Width, int Height, int HotspotX, int HotspotY, uint[] Pixels);

/// <summary>Cliente de VNC (protocolo RFB 3.3 a 3.8, RFC 6143). Los eventos llegan en el hilo de <see cref="RunAsync"/>.</summary>
/// <param name="stream">Conexión con el servidor; pasa a ser de esta clase.</param>
/// <param name="askPassword">Se llama solo si el servidor pide contraseña; <c>null</c> cancela.</param>
public sealed class RfbClient(Stream stream, Func<Task<string?>> askPassword) : IDisposable
{
    private const int SecurityNone = 1;
    private const int SecurityVncAuthentication = 2;
    private const int DesktopSizeEncoding = -223;
    private const int CursorEncoding = -239;
    private const int ExtendedDesktopSizeEncoding = -308;
    private const int MaxCursorSize = 512;
    private const int MaxTextLength = 1024 * 1024;

    private static readonly int[] Encodings =
        [RfbDecoder.Zrle, RfbDecoder.Hextile, RfbDecoder.CopyRect, RfbDecoder.Raw,
            ExtendedDesktopSizeEncoding, DesktopSizeEncoding, CursorEncoding];

    private readonly RfbReader _reader = new(new BufferedStream(stream, 64 * 1024));
    private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
    private uint _screenId;
    private uint _screenFlags;

    /// <summary>Conectado y listo para recibir la imagen.</summary>
    public event Action? Connected;

    /// <summary>Ha cambiado la imagen, o también su tamaño.</summary>
    public event Action? Updated;

    public event Action<string>? ClipboardReceived;

    /// <summary>El servidor no dibuja el puntero en la imagen: hay que mostrar este.</summary>
    public event Action<RfbCursor>? CursorChanged;

    public Framebuffer Framebuffer { get; } = new();

    /// <summary>El servidor permite cambiar la resolución con <see cref="RequestSize"/>.</summary>
    public bool CanResize { get; private set; }

    /// <summary>Conecta y atiende al servidor hasta que se cierre la conexión.</summary>
    /// <exception cref="RfbException">Rechazo o error de protocolo.</exception>
    /// <exception cref="IOException">Se ha cortado la conexión.</exception>
    public async Task RunAsync()
    {
        await HandshakeAsync().ConfigureAwait(false);
        var writer = WriteOutgoingAsync();
        try
        {
            SendSetup();
            Connected?.Invoke();
            RequestUpdate(incremental: false);
            using var decoder = new RfbDecoder(_reader, Framebuffer);
            while (true)
                ReadMessage(decoder);
        }
        finally
        {
            _outgoing.Writer.TryComplete();
            stream.Dispose();
            await writer.ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _outgoing.Writer.TryComplete();
        stream.Dispose();
    }

    public void SendKey(uint keysym, bool down)
    {
        var message = new byte[8];
        message[0] = 4;
        message[1] = down ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), keysym);
        Send(message);
    }

    /// <param name="buttons">Bit 0 izquierdo, 1 central, 2 derecho, 3 y 4 rueda vertical, 5 y 6 horizontal.</param>
    public void SendPointer(int x, int y, byte buttons)
    {
        var message = new byte[6];
        message[0] = 5;
        message[1] = buttons;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), (ushort)y);
        Send(message);
    }

    /// <summary>El protocolo solo admite Latin-1; lo demás se sustituye por «?».</summary>
    public void SendClipboard(string text)
    {
        var content = Encoding.Latin1.GetBytes(text.ReplaceLineEndings("\n"));
        if (content.Length > MaxTextLength)
            return;
        var message = new byte[8 + content.Length];
        message[0] = 6;
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4), content.Length);
        content.CopyTo(message, 8);
        Send(message);
    }

    public void RequestSize(int width, int height)
    {
        if (!CanResize || width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
            return;
        var message = new byte[24];
        message[0] = 251;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), (ushort)height);
        message[6] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(8), _screenId);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(16), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(18), (ushort)height);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(20), _screenFlags);
        Send(message);
    }

    /// <summary>Respuesta de la autenticación VNC: el desafío cifrado con DES y la contraseña como clave.</summary>
    internal static byte[] AnswerChallenge(string password, byte[] challenge)
    {
        var key = new byte[8];
        var bytes = Encoding.Latin1.GetBytes(password);
        for (var i = 0; i < Math.Min(8, bytes.Length); i++)
        {
            // VNC usa los bits de cada byte en orden inverso.
            for (var bit = 0; bit < 8; bit++)
                key[i] |= (byte)(((bytes[i] >> bit) & 1) << (7 - bit));
        }

        using var des = DES.Create();
        try
        {
            des.Key = key;
        }
        catch (CryptographicException ex)
        {
            // .NET rechaza las claves débiles de DES, como la de una contraseña vacía.
            throw new RfbException("La contraseña no es correcta.", ex);
        }

        return des.EncryptEcb(challenge, PaddingMode.None);
    }

    private async Task HandshakeAsync()
    {
        var version = Encoding.ASCII.GetString(_reader.ReadBytes(12));
        if (!version.StartsWith("RFB ", StringComparison.Ordinal) || !int.TryParse(version.AsSpan(4, 3), out var major)
            || !int.TryParse(version.AsSpan(8, 3), out var minor))
            throw new RfbException("El equipo no responde como un servidor VNC.");
        // Algunos servidores anuncian versiones propias (3.889 en macOS, 4.x en RealVNC) y entienden 3.8.
        minor = major > 3 || minor >= 8 ? 8 : minor == 7 ? 7 : 3;
        stream.Write(Encoding.ASCII.GetBytes($"RFB 003.00{minor}\n"));

        var security = minor == 3 ? (int)_reader.ReadUInt32() : ChooseSecurity();
        if (security == 0)
            throw new RfbException($"El servidor ha rechazado la conexión: {ReadText()}");
        if (security is not (SecurityNone or SecurityVncAuthentication))
            throw UnsupportedSecurity([security]);

        if (security == SecurityVncAuthentication)
        {
            var challenge = _reader.ReadBytes(16);
            var password = await askPassword().ConfigureAwait(false) ?? throw new RfbCancelledException();
            stream.Write(AnswerChallenge(password, challenge));
        }

        // Antes de 3.8 no hay resultado si no hubo autenticación.
        if ((security == SecurityVncAuthentication || minor == 8) && _reader.ReadUInt32() != 0)
        {
            var reason = minor == 8 ? ReadText() : "";
            throw new RfbException(reason.Length > 0 ? $"El servidor ha rechazado la contraseña: {reason}" : "La contraseña no es correcta.");
        }

        stream.WriteByte(1); // Compartida: no expulsa a otros usuarios conectados.
        int width = _reader.ReadUInt16(), height = _reader.ReadUInt16();
        _reader.Skip(16);
        _ = ReadText();
        Framebuffer.Resize(width, height);
    }

    private int ChooseSecurity()
    {
        var types = _reader.ReadBytes(_reader.ReadByte());
        if (types.Length == 0)
            return 0;
        var choice = types.Contains((byte)SecurityNone) ? SecurityNone
            : types.Contains((byte)SecurityVncAuthentication) ? SecurityVncAuthentication
            : throw UnsupportedSecurity(types.Select(t => (int)t));
        stream.WriteByte((byte)choice);
        return choice;
    }

    private static RfbException UnsupportedSecurity(IEnumerable<int> types) => new(
        "El servidor exige un tipo de seguridad que RemoteConnect no admite. Actívale la autenticación por contraseña de VNC "
        + $"(VncAuth). Tipos ofrecidos: {string.Join(", ", types)}.");

    private void SendSetup()
    {
        // 32 bits por píxel, 24 de color, little-endian: rojo en 16, verde en 8 y azul en 0.
        Send([0, 0, 0, 0, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0]);

        var message = new byte[4 + Encodings.Length * 4];
        message[0] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)Encodings.Length);
        for (var i = 0; i < Encodings.Length; i++)
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4 + i * 4), Encodings[i]);
        Send(message);
    }

    private void RequestUpdate(bool incremental)
    {
        var message = new byte[10];
        message[0] = 3;
        message[1] = incremental ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(6), (ushort)Framebuffer.Width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8), (ushort)Framebuffer.Height);
        Send(message);
    }

    private void ReadMessage(RfbDecoder decoder)
    {
        switch (_reader.ReadByte())
        {
            case 0:
                ReadFramebufferUpdate(decoder);
                break;
            case 1: // Paleta de color: no se usa con color real.
                _reader.Skip(3);
                _reader.Skip(_reader.ReadUInt16() * 6L);
                break;
            case 2: // Pitido.
                break;
            case 3:
                _reader.Skip(3);
                ClipboardReceived?.Invoke(ReadText());
                break;
            case var type:
                throw new RfbException($"El servidor ha enviado un mensaje desconocido ({type}).");
        }
    }

    private void ReadFramebufferUpdate(RfbDecoder decoder)
    {
        _reader.Skip(1);
        var resized = false;
        for (var count = _reader.ReadUInt16(); count > 0; count--)
        {
            int x = _reader.ReadUInt16(), y = _reader.ReadUInt16(), width = _reader.ReadUInt16(), height = _reader.ReadUInt16();
            var encoding = _reader.ReadInt32();
            if (encoding == ExtendedDesktopSizeEncoding)
            {
                ReadScreens();
                // «y» es el resultado de nuestra petición; si no es 0, el tamaño no ha cambiado.
                resized |= y == 0 && Resize(width, height);
            }
            else if (encoding == DesktopSizeEncoding)
            {
                resized |= Resize(width, height);
            }
            else if (encoding == CursorEncoding)
            {
                ReadCursor(x, y, width, height);
            }
            else
            {
                decoder.Decode(encoding, x, y, width, height);
            }
        }

        Updated?.Invoke();
        RequestUpdate(incremental: !resized);
    }

    private bool Resize(int width, int height)
    {
        if (width == Framebuffer.Width && height == Framebuffer.Height)
            return false;
        Framebuffer.Resize(width, height);
        return true;
    }

    private void ReadCursor(int hotspotX, int hotspotY, int width, int height)
    {
        if (width > MaxCursorSize || height > MaxCursorSize)
            throw new RfbException("El servidor ha enviado un puntero no válido.");
        var content = _reader.ReadBytes(width * height * 4);
        var stride = (width + 7) / 8;
        var mask = _reader.ReadBytes(stride * height);
        var pixels = new uint[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            int px = i % width, py = i / width;
            if ((mask[py * stride + px / 8] & (0x80 >> (px % 8))) != 0)
                pixels[i] = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(i * 4)) | 0xFF000000;
        }

        CursorChanged?.Invoke(new RfbCursor(width, height, hotspotX, hotspotY, pixels));
    }

    private void ReadScreens()
    {
        var count = _reader.ReadByte();
        _reader.Skip(3);
        for (var i = 0; i < count; i++)
        {
            var id = _reader.ReadUInt32();
            _reader.Skip(8);
            var flags = _reader.ReadUInt32();
            if (i == 0)
                (_screenId, _screenFlags) = (id, flags);
        }

        CanResize = true;
    }

    private string ReadText()
    {
        var length = _reader.ReadUInt32();
        var text = Encoding.Latin1.GetString(_reader.ReadBytes((int)Math.Min(length, MaxTextLength)));
        _reader.Skip(length - text.Length);
        return text;
    }

    private void Send(byte[] message) => _outgoing.Writer.TryWrite(message);

    /// <summary>Se escribe aparte para que una red lenta no bloquee la interfaz.</summary>
    private async Task WriteOutgoingAsync()
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
                await stream.WriteAsync(message).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // La lectura detecta el mismo corte e informa de él.
        }
    }
}
