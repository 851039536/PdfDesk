namespace PdfDesk.Rendering;

/// <summary>
/// Rotation-aware mapping between PDF page points (origin bottom-left, y-up)
/// and a rotated, y-down raster or view space.
/// </summary>
public static class PageTransform
{
    public static (double Width, double Height) RotatedSize(double widthPoints, double heightPoints, int rotation)
    {
        return (rotation & 1) == 0
            ? (widthPoints, heightPoints)
            : (heightPoints, widthPoints);
    }

    /// <summary>Maps a page point to y-down view coordinates of the rotated page.</summary>
    public static (double X, double Y) PageToView(
        double x,
        double y,
        double widthPoints,
        double heightPoints,
        int rotation,
        double unitsPerPoint)
    {
        double w = widthPoints * unitsPerPoint;
        double h = heightPoints * unitsPerPoint;

        return (rotation & 3) switch
        {
            0 => (x * unitsPerPoint, h - y * unitsPerPoint),
            1 => (y * unitsPerPoint, x * unitsPerPoint),
            2 => (w - x * unitsPerPoint, y * unitsPerPoint),
            _ => (h - y * unitsPerPoint, w - x * unitsPerPoint),
        };
    }

    /// <summary>Maps y-down view coordinates of the rotated page back to page points.</summary>
    public static (double X, double Y) ViewToPage(
        double viewX,
        double viewY,
        double widthPoints,
        double heightPoints,
        int rotation,
        double unitsPerPoint)
    {
        double w = widthPoints * unitsPerPoint;
        double h = heightPoints * unitsPerPoint;

        return (rotation & 3) switch
        {
            0 => (viewX / unitsPerPoint, heightPoints - viewY / unitsPerPoint),
            1 => (viewY / unitsPerPoint, viewX / unitsPerPoint),
            2 => (widthPoints - viewX / unitsPerPoint, viewY / unitsPerPoint),
            _ => (widthPoints - viewY / unitsPerPoint, heightPoints - viewX / unitsPerPoint),
        };
    }
}
