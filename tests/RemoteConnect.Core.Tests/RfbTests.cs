using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RemoteConnect.Core.Vnc;

namespace RemoteConnect.Core.Tests;

public class RfbTests
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF;

    [Fact]
    public void Challenge_response_matches_openssl()
    {
        // openssl enc -des-ecb -nopad, con los bits de cada byte de «password» invertidos.
        var response = RfbClient.AnswerChallenge("password", [.. Enumerable.Range(0, 16).Select(i => (byte)i)]);

        Assert.Equal("B866924125C8EEBB9DEBC1DB61C538E2", Convert.ToHexString(response));
    }

    [Fact]
    public async Task Connects_with_password_and_decodes_the_image()
    {
        var server = new Message().Text("RFB 003.008\n").Bytes(1, 2).Bytes(new byte[16]).U32(0).ServerInit(4, 2)
            .Update(1).Rect(0, 0, 4, 2, RfbDecoder.Raw).Pixels(Red, Red, Red, Red, Green, Green, Green, Green)
            .Update(1).Rect(0, 0, 2, 1, RfbDecoder.CopyRect).U16(2).U16(1);

        var (client, stream) = await RunAsync(server, "clave");

        Assert.Equal([Green, Green, Red, Red, Green, Green, Green, Green], client.Framebuffer.Pixels.ToArray());
        var expected = new Message().Text("RFB 003.008\n").Bytes(2).Bytes(RfbClient.AnswerChallenge("clave", new byte[16])).Bytes(1);
        Assert.Equal(expected.ToArray(), stream.Written.ToArray()[..expected.ToArray().Length]);
    }

    [Theory]
    [InlineData("RFB 003.003\n")]
    [InlineData("RFB 003.007\n")]
    [InlineData("RFB 003.889\n")]
    public async Task Supports_other_versions_without_password(string version)
    {
        var server = new Message().Text(version);
        server = version == "RFB 003.003\n" ? server.U32(1) : server.Bytes(1, 1);
        if (version == "RFB 003.889\n")
            server.U32(0);
        server.ServerInit(1, 1).Update(1).Rect(0, 0, 1, 1, RfbDecoder.Raw).Pixels(Blue);

        var (client, _) = await RunAsync(server, null);

        Assert.Equal([Blue], client.Framebuffer.Pixels.ToArray());
    }

    [Fact]
    public async Task Reports_why_the_server_rejects()
    {
        var wrongPassword = new Message().Text("RFB 003.008\n").Bytes(1, 2).Bytes(new byte[16]).U32(1).LongText("Authentication failure");
        var ex = await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(wrongPassword, "mala"));
        Assert.Contains("Authentication failure", ex.Message);

        var blocked = new Message().Text("RFB 003.008\n").Bytes(0).LongText("Too many attempts");
        ex = await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(blocked, null));
        Assert.Contains("Too many attempts", ex.Message);

        var unsupported = new Message().Text("RFB 003.008\n").Bytes(1, 19);
        ex = await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(unsupported, null));
        Assert.Contains("19", ex.Message);

        await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(new Message().Text("SSH-2.0-OpenSSH_9\n"), null));
    }

    [Fact]
    public async Task Decodes_hextile()
    {
        var server = NoPassword(17, 2)
            .Update(1).Rect(0, 0, 17, 2, RfbDecoder.Hextile)
            // Fondo rojo, primer plano verde y un subrectángulo de 2×1 en (1,1).
            .Bytes(2 | 4 | 8).Pixels(Red, Green).Bytes(1, 0x11, 0x10)
            // Segundo mosaico: hereda el fondo.
            .Bytes(0);

        var (client, _) = await RunAsync(server, null);

        var expected = Enumerable.Repeat(Red, 34).ToArray();
        expected[17 + 1] = expected[17 + 2] = Green;
        Assert.Equal(expected, client.Framebuffer.Pixels.ToArray());
    }

    [Fact]
    public async Task Decodes_every_kind_of_zrle_tile_over_one_zlib_stream()
    {
        byte[] red = [0, 0, 255], green = [0, 255, 0], blue = [255, 0, 0];
        byte[][] tiles =
        [
            [0, .. red, .. green, .. blue, .. red, .. green, .. blue], // Sin comprimir.
            [1, .. blue],                                             // Un color.
            [2, .. red, .. green, 0b01000000, 0b10100000],            // Paleta de 2: 010 / 101.
            [3, .. red, .. green, .. blue, 0b00011000, 0b10000100],   // Paleta de 3: 012 / 201.
            [128, .. red, 3, .. green, 1],                            // Series: 4 rojos y 2 verdes.
            [130, .. red, .. blue, 0, 129, 4],                        // Series con paleta: 1 rojo y 5 azules.
        ];
        uint[][] images =
        [
            [Red, Green, Blue, Red, Green, Blue],
            [Blue, Blue, Blue, Blue, Blue, Blue],
            [Red, Green, Red, Green, Red, Green],
            [Red, Green, Blue, Blue, Red, Green],
            [Red, Red, Red, Red, Green, Green],
            [Red, Blue, Blue, Blue, Blue, Blue],
        ];
        var server = NoPassword(3, 2 * tiles.Length);
        using var compressed = new MemoryStream();
        using var zlib = new ZLibStream(compressed, CompressionLevel.Optimal);
        for (var i = 0; i < tiles.Length; i++)
        {
            zlib.Write(tiles[i]);
            zlib.Flush();
            server.Update(1).Rect(0, i * 2, 3, 2, RfbDecoder.Zrle).U32((uint)compressed.Length).Bytes(compressed.ToArray());
            compressed.SetLength(0);
        }

        var (client, _) = await RunAsync(server, null);

        Assert.Equal(images.SelectMany(i => i), client.Framebuffer.Pixels.ToArray());
    }

    [Fact]
    public async Task Rejects_images_outside_the_screen_or_damaged()
    {
        await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(
            NoPassword(4, 4).Update(1).Rect(3, 0, 2, 1, RfbDecoder.Raw).Pixels(Red, Red), null));
        await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(
            NoPassword(4, 4).Update(1).Rect(0, 0, 4, 4, RfbDecoder.Zrle).U32(4).Bytes(1, 2, 3, 4), null));
        await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(
            NoPassword(4, 4).Update(1).Rect(0, 0, 0, 0, RfbDecoder.CopyRect + 100), null));
        await Assert.ThrowsAsync<RfbException>(() => ConnectAsync(NoPassword(65535, 65535), null));
    }

    [Fact]
    public async Task Handles_resize_cursor_and_clipboard()
    {
        var server = NoPassword(2, 2)
            .Update(1).Rect(0, 0, 3, 1, -308).Bytes(1, 0, 0, 0).U32(7).U16(0).U16(0).U16(3).U16(1).U32(0)
            // Puntero de 2×1 con el segundo píxel transparente.
            .Update(1).Rect(1, 0, 2, 1, -239).Pixels(Red, Green).Bytes(0b10000000)
            .Bytes(3, 0, 0, 0).LongText("año");
        RfbCursor? cursor = null;
        string? clipboard = null;

        var (client, _) = await RunAsync(server, null, c =>
        {
            c.CursorChanged += value => cursor = value;
            c.ClipboardReceived += value => clipboard = value;
        });

        Assert.Equal((3, 1, true), (client.Framebuffer.Width, client.Framebuffer.Height, client.CanResize));
        Assert.Equal([Red, 0u], cursor!.Pixels);
        Assert.Equal(1, cursor.HotspotX);
        Assert.Equal("año", clipboard);
    }

    private static Message NoPassword(int width, int height) =>
        new Message().Text("RFB 003.008\n").Bytes(1, 1).U32(0).ServerInit(width, height);

    /// <summary>Atiende el guion completo; el servidor «corta» al acabarse.</summary>
    private static async Task<(RfbClient, ScriptedStream)> RunAsync(Message server, string? password, Action<RfbClient>? setup = null)
    {
        var stream = new ScriptedStream(server.ToArray());
        var client = new RfbClient(stream, () => Task.FromResult(password));
        setup?.Invoke(client);
        await Assert.ThrowsAsync<EndOfStreamException>(client.RunAsync);
        return (client, stream);
    }

    private static Task ConnectAsync(Message server, string? password) =>
        new RfbClient(new ScriptedStream(server.ToArray()), () => Task.FromResult(password)).RunAsync();

    private sealed class Message
    {
        private readonly List<byte> _content = [];

        public byte[] ToArray() => [.. _content];

        public Message Bytes(params byte[] bytes)
        {
            _content.AddRange(bytes);
            return this;
        }

        public Message Text(string text) => Bytes(Encoding.Latin1.GetBytes(text));
        public Message LongText(string text) => U32((uint)text.Length).Text(text);
        public Message U16(int value) => Bytes((byte)(value >> 8), (byte)value);

        public Message U32(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return Bytes(bytes);
        }

        public Message ServerInit(int width, int height) => U16(width).U16(height).Bytes(new byte[16]).LongText("prueba");
        public Message Update(int rectangles) => Bytes(0, 0).U16(rectangles);
        public Message Rect(int x, int y, int width, int height, int encoding) => U16(x).U16(y).U16(width).U16(height).U32((uint)encoding);

        public Message Pixels(params uint[] colors)
        {
            foreach (var color in colors)
                Bytes((byte)color, (byte)(color >> 8), (byte)(color >> 16), 0);
            return this;
        }
    }

    private sealed class ScriptedStream(byte[] input) : MemoryStream(input, writable: false)
    {
        public MemoryStream Written { get; } = new();
        public override bool CanWrite => true;
        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => Written.Write(buffer);
        public override void WriteByte(byte value) => Written.WriteByte(value);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Written.Write(buffer.Span);
            return default;
        }
    }
}
