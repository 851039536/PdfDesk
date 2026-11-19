namespace PdfDesk.Rendering;

/// <summary>Rendered tile in BGRA (premultiplication irrelevant: pages are opaque).</summary>
public sealed class TilePixels
{
    public TilePixels(int width, int height)
    {
        Width = width;
        Height = height;
        Stride = width * 4;
        Buffer = GC.AllocateUninitializedArray<byte>(width * height * 4);
    }

    public byte[] Buffer { get; }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    public long ByteCount => Buffer.LongLength;

    public ReadOnlySpan<byte> Pixels => Buffer.AsSpan(0, Width * Height * 4);
}
