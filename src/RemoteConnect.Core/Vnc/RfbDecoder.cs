using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace RemoteConnect.Core.Vnc;

/// <summary>Decodifica los rectángulos en el formato de píxel que pide <see cref="RfbClient"/>: 0x00RRGGBB little-endian.</summary>
internal sealed class RfbDecoder(RfbReader reader, Framebuffer framebuffer) : IDisposable
{
    public const int Raw = 0;
    public const int CopyRect = 1;
    public const int Hextile = 5;
    public const int Zrle = 16;

    private const uint Opaque = 0xFF000000;
    private const int HextileSize = 16;
    private const int ZrleTileSize = 64;
    private const int MaxCompressedSize = 256 * 1024 * 1024;

    private readonly uint[] _palette = new uint[127];
    private readonly CompressedQueue _compressed = new();
    private ZLibStream? _zlib;
    private RfbReader? _zrle;

    public void Dispose() => _zlib?.Dispose();

    public void Decode(int encoding, int x, int y, int width, int height)
    {
        framebuffer.CheckBounds(x, y, width, height);
        switch (encoding)
        {
            case Raw:
                DecodeRaw(x, y, width, height);
                break;
            case CopyRect:
                var sourceX = reader.ReadUInt16();
                var sourceY = reader.ReadUInt16();
                framebuffer.CheckBounds(sourceX, sourceY, width, height);
                lock (framebuffer.SyncRoot)
                    framebuffer.Copy(sourceX, sourceY, x, y, width, height);
                break;
            case Hextile:
                DecodeHextile(x, y, width, height);
                break;
            case Zrle:
                DecodeZrle(x, y, width, height);
                break;
            default:
                throw new RfbException($"El servidor usa una codificación no admitida ({encoding}).");
        }
    }

    private void DecodeRaw(int x, int y, int width, int height)
    {
        var line = new uint[width];
        for (var row = 0; row < height; row++)
        {
            reader.ReadExactly(MemoryMarshal.AsBytes(line.AsSpan()));
            for (var i = 0; i < width; i++)
                line[i] = FromWire(line[i]);
            lock (framebuffer.SyncRoot)
                line.CopyTo(framebuffer.Row(x, y + row, width));
        }
    }

    private void DecodeHextile(int x, int y, int width, int height)
    {
        const int rawTile = 1, hasBackground = 2, hasForeground = 4, hasSubrects = 8, coloured = 16;
        uint background = Opaque, foreground = Opaque;

        for (var ty = y; ty < y + height; ty += HextileSize)
        {
            for (var tx = x; tx < x + width; tx += HextileSize)
            {
                var tileWidth = Math.Min(HextileSize, x + width - tx);
                var tileHeight = Math.Min(HextileSize, y + height - ty);
                var flags = reader.ReadByte();
                if ((flags & rawTile) != 0)
                {
                    DecodeRaw(tx, ty, tileWidth, tileHeight);
                    continue;
                }

                if ((flags & hasBackground) != 0)
                    background = ReadPixel();
                if ((flags & hasForeground) != 0)
                    foreground = ReadPixel();
                lock (framebuffer.SyncRoot)
                    framebuffer.Fill(tx, ty, tileWidth, tileHeight, background);
                if ((flags & hasSubrects) == 0)
                    continue;

                for (var count = reader.ReadByte(); count > 0; count--)
                {
                    var color = (flags & coloured) != 0 ? ReadPixel() : foreground;
                    int position = reader.ReadByte(), size = reader.ReadByte();
                    int sx = position >> 4, sy = position & 15, sw = (size >> 4) + 1, sh = (size & 15) + 1;
                    if (sx + sw > tileWidth || sy + sh > tileHeight)
                        throw Corrupt();
                    lock (framebuffer.SyncRoot)
                        framebuffer.Fill(tx + sx, ty + sy, sw, sh, color);
                }
            }
        }
    }

    private void DecodeZrle(int x, int y, int width, int height)
    {
        var length = reader.ReadUInt32();
        if (length > MaxCompressedSize)
            throw Corrupt();
        // Un único flujo zlib para toda la conexión: lo que sobre de un rectángulo se lee con el siguiente.
        _compressed.Append(reader.ReadBytes((int)length));
        _zlib ??= new ZLibStream(_compressed, CompressionMode.Decompress);
        _zrle ??= new RfbReader(_zlib);

        Span<uint> tile = stackalloc uint[ZrleTileSize * ZrleTileSize];
        try
        {
            for (var ty = y; ty < y + height; ty += ZrleTileSize)
            {
                for (var tx = x; tx < x + width; tx += ZrleTileSize)
                {
                    var tileWidth = Math.Min(ZrleTileSize, x + width - tx);
                    var tileHeight = Math.Min(ZrleTileSize, y + height - ty);
                    var pixels = tile[..(tileWidth * tileHeight)];
                    DecodeZrleTile(_zrle, pixels, tileWidth);
                    lock (framebuffer.SyncRoot)
                    {
                        for (var row = 0; row < tileHeight; row++)
                            pixels.Slice(row * tileWidth, tileWidth).CopyTo(framebuffer.Row(tx, ty + row, tileWidth));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            // Aquí un final prematuro es del bloque comprimido, no de la conexión.
            throw Corrupt(ex);
        }
    }

    private void DecodeZrleTile(RfbReader source, Span<uint> pixels, int width)
    {
        int type = source.ReadByte();
        switch (type)
        {
            case 0:
                for (var i = 0; i < pixels.Length; i++)
                    pixels[i] = ReadCompactPixel(source);
                break;

            case 1:
                pixels.Fill(ReadCompactPixel(source));
                break;

            case <= 16:
                ReadPalette(source, type);
                var bits = type == 2 ? 1 : type <= 4 ? 2 : 4;
                for (var start = 0; start < pixels.Length; start += width)
                {
                    int current = 0, available = 0;
                    for (var i = 0; i < width; i++)
                    {
                        if (available == 0)
                        {
                            current = source.ReadByte();
                            available = 8;
                        }

                        available -= bits;
                        pixels[start + i] = PaletteColor((current >> available) & ((1 << bits) - 1), type);
                    }
                }

                break;

            case 128:
                for (var i = 0; i < pixels.Length;)
                    i += FillRun(pixels[i..], ReadCompactPixel(source), ReadRunLength(source));
                break;

            case >= 130:
                var size = type - 128;
                ReadPalette(source, size);
                for (var i = 0; i < pixels.Length;)
                {
                    int index = source.ReadByte();
                    var run = (index & 128) != 0 ? ReadRunLength(source) : 1;
                    i += FillRun(pixels[i..], PaletteColor(index & 127, size), run);
                }

                break;

            default:
                throw Corrupt();
        }
    }

    private static int FillRun(Span<uint> pixels, uint color, int length)
    {
        if (length > pixels.Length)
            throw Corrupt();
        pixels[..length].Fill(color);
        return length;
    }

    private static int ReadRunLength(RfbReader source)
    {
        var length = 1;
        byte part;
        do
        {
            part = source.ReadByte();
            length += part;
            if (length > ZrleTileSize * ZrleTileSize)
                throw Corrupt();
        }
        while (part == 255);
        return length;
    }

    private void ReadPalette(RfbReader source, int size)
    {
        for (var i = 0; i < size; i++)
            _palette[i] = ReadCompactPixel(source);
    }

    private uint PaletteColor(int index, int size) => index < size ? _palette[index] : throw Corrupt();

    private uint ReadPixel()
    {
        Span<byte> buffer = stackalloc byte[4];
        reader.ReadExactly(buffer);
        return BinaryPrimitives.ReadUInt32LittleEndian(buffer) | Opaque;
    }

    /// <summary>ZRLE omite el byte que no se usa.</summary>
    private static uint ReadCompactPixel(RfbReader source)
    {
        Span<byte> buffer = stackalloc byte[3];
        source.ReadExactly(buffer);
        return Opaque | (uint)(buffer[2] << 16 | buffer[1] << 8 | buffer[0]);
    }

    private static uint FromWire(uint pixel) =>
        (BitConverter.IsLittleEndian ? pixel : BinaryPrimitives.ReverseEndianness(pixel)) | Opaque;

    private static RfbException Corrupt(Exception? inner = null) => new("El servidor ha enviado una imagen dañada.", inner);

    /// <summary>Datos comprimidos pendientes; se agotan entre rectángulos y siguen después.</summary>
    private sealed class CompressedQueue : Stream
    {
        private readonly Queue<byte[]> _blocks = new();
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Append(byte[] block)
        {
            if (block.Length > 0)
                _blocks.Enqueue(block);
        }

        public override int Read(Span<byte> buffer)
        {
            if (!_blocks.TryPeek(out var block))
                return 0;
            var count = Math.Min(buffer.Length, block.Length - _offset);
            block.AsSpan(_offset, count).CopyTo(buffer);
            _offset += count;
            if (_offset == block.Length)
            {
                _blocks.Dequeue();
                _offset = 0;
            }

            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
