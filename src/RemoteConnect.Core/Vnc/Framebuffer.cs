namespace RemoteConnect.Core.Vnc;

/// <summary>Imagen remota en BGRA de 32 bits. Hay que bloquear <see cref="SyncRoot"/> para leerla.</summary>
public sealed class Framebuffer
{
    private const int MaxPixels = 8192 * 8192;

    private uint[] _pixels = [];

    public Lock SyncRoot { get; } = new();
    public int Width { get; private set; }
    public int Height { get; private set; }
    public ReadOnlySpan<uint> Pixels => _pixels;

    internal void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            throw new RfbException($"El servidor ha indicado un tamaño de pantalla no válido ({width}×{height}).");
        lock (SyncRoot)
        {
            _pixels = new uint[width * height];
            Width = width;
            Height = height;
        }
    }

    internal void CheckBounds(int x, int y, int width, int height)
    {
        if (x + width > Width || y + height > Height)
            throw new RfbException("El servidor ha enviado una imagen fuera de la pantalla.");
    }

    internal Span<uint> Row(int x, int y, int width) => _pixels.AsSpan(y * Width + x, width);

    internal void Fill(int x, int y, int width, int height, uint color)
    {
        for (var row = 0; row < height; row++)
            Row(x, y + row, width).Fill(color);
    }

    internal void Copy(int sourceX, int sourceY, int x, int y, int width, int height)
    {
        // Las zonas pueden solaparse: se recorre en el sentido que no pisa lo que falta por copiar.
        for (var i = 0; i < height; i++)
        {
            var row = sourceY < y ? height - 1 - i : i;
            Row(sourceX, sourceY + row, width).CopyTo(Row(x, y + row, width));
        }
    }
}
