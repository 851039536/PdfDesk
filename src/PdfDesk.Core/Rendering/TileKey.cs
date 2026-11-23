namespace PdfDesk.Rendering;

public readonly record struct TileKey(
    int PageIndex,
    int ScaleBucket,
    int RotationQuarter,
    int TileX,
    int TileY)
{
    public float Scale => (float)ZoomMath.ScaleFromBucket(ScaleBucket);
}

public readonly record struct TileRequest(
    TileKey Key,
    int UserRotation,
    int Priority,
    int Generation)
{
    public int PageIndex => Key.PageIndex;
}

public static class RenderPriority
{
    /// <summary>Whole-page low-resolution stand-in, always served before sharp tiles.</summary>
    public const int Placeholder = -1;

    public const int VisibleTile = 0;
    public const int VisiblePageRemainder = 1;
    public const int AdjacentPage = 2;
    public const int Thumbnail = 3;
    public const int Prefetch = 4;
}
