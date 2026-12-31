using System.Buffers.Binary;

namespace RemoteConnect.Core.Vnc;

/// <summary>Lectura de los tipos básicos de RFB, todos en big-endian.</summary>
internal sealed class RfbReader(Stream stream)
{
    public byte ReadByte()
    {
        Span<byte> buffer = stackalloc byte[1];
        stream.ReadExactly(buffer);
        return buffer[0];
    }

    public ushort ReadUInt16()
    {
        Span<byte> buffer = stackalloc byte[2];
        stream.ReadExactly(buffer);
        return BinaryPrimitives.ReadUInt16BigEndian(buffer);
    }

    public uint ReadUInt32()
    {
        Span<byte> buffer = stackalloc byte[4];
        stream.ReadExactly(buffer);
        return BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    public int ReadInt32() => (int)ReadUInt32();

    public void ReadExactly(Span<byte> buffer) => stream.ReadExactly(buffer);

    public byte[] ReadBytes(int count)
    {
        var buffer = new byte[count];
        stream.ReadExactly(buffer);
        return buffer;
    }

    public void Skip(long count)
    {
        Span<byte> buffer = stackalloc byte[1024];
        while (count > 0)
        {
            var part = buffer[..(int)Math.Min(count, buffer.Length)];
            stream.ReadExactly(part);
            count -= part.Length;
        }
    }
}
