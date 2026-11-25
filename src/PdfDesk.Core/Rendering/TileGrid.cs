namespace PdfDesk.Rendering;

/// <summary>
/// 一页在某个缩放档位下的瓦片网格。绘制（PdfCanvasHost）与调度（DocumentTabViewModel）
/// 必须用同一份计算，否则两边算出的行/列不一致，会出现反复请求同一张瓦片或整条空白。
/// </summary>
public readonly record struct TileGrid(int Columns, int Rows, double DipPerTilePixel)
{
    /// <param name="rotatedWidthPoints">用户旋转后的页面显示宽（点）。</param>
    /// <param name="rotatedHeightPoints">用户旋转后的页面显示高（点）。</param>
    /// <param name="scaleBucket">设备像素每点的量化档位。</param>
    /// <param name="unitsPerPoint">每个页面点对应的 DIP。</param>
    public static TileGrid For(
        double rotatedWidthPoints,
        double rotatedHeightPoints,
        int scaleBucket,
        double unitsPerPoint)
    {
        double scale = ZoomMath.ScaleFromBucket(scaleBucket);
        return new TileGrid(
            Math.Max(1, (int)Math.Ceiling(rotatedWidthPoints * scale / TileRenderer.TileSize)),
            Math.Max(1, (int)Math.Ceiling(rotatedHeightPoints * scale / TileRenderer.TileSize)),
            unitsPerPoint / scale);
    }

    /// <summary>一张瓦片在文档坐标里覆盖的 DIP。</summary>
    public double DipPerTile => DipPerTilePixel * TileRenderer.TileSize;
}
