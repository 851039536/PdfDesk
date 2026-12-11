using PdfDesk.Pdf;

namespace PdfDesk.Ocr;

/// <summary>用户空间（原点左下、y 向上）的轴对齐包围盒。</summary>
public readonly record struct OcrUserBox(double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;

    public double Height => Top - Bottom;
}

/// <summary>
/// 识别结果与 PDF 坐标系之间的换算（纯函数）。
///
/// 关键约定：OCR 只按页面**自身的 /Rotate** 渲染（不叠加用户的额外旋转），
/// 所以识别框先除以缩放得到「显示点」，再按 /Rotate 的 0/90/180/270 逆映射回用户空间。
/// 这样无论用户之后怎么旋转/缩放，行框都能用现有的 <c>PageTransform</c> 正确画出，
/// 也不需要在旋转后重新识别。
/// </summary>
public static class OcrGeometry
{
    /// <summary>识别渲染的单边像素上限（超过则整体缩小，避免为超大页面分配上百 MB）。</summary>
    public const int MaxRenderSide = 4000;

    /// <summary>识别渲染的总像素上限（约 12 MP，A4 300 DPI 也在范围内）。</summary>
    public const long MaxRenderPixels = 12_000_000;

    /// <summary>
    /// 按 DPI 计算渲染尺寸与实际缩放。页面过大时按比例缩小，保证单边与总像素都不超限。
    /// 返回的 <c>Scale</c> 是「像素 / 显示点」，换算行框时必须用它，而不是原始 dpi/72。
    /// </summary>
    public static (int Width, int Height, double Scale) RenderSize(
        double displayWidthPoints, double displayHeightPoints, int dpi,
        int maxSide = MaxRenderSide, long maxPixels = MaxRenderPixels)
    {
        double pointsW = Math.Max(1, displayWidthPoints);
        double pointsH = Math.Max(1, displayHeightPoints);
        double scale = Math.Max(1, dpi) / 72.0;

        double sideFactor = Math.Min(maxSide / (pointsW * scale), maxSide / (pointsH * scale));
        double pixelFactor = Math.Sqrt(maxPixels / Math.Max(1.0, pointsW * pointsH * scale * scale));
        double factor = Math.Min(1.0, Math.Min(sideFactor, pixelFactor));
        scale *= factor;

        int width = Math.Max(1, (int)Math.Ceiling(pointsW * scale));
        int height = Math.Max(1, (int)Math.Ceiling(pointsH * scale));

        // 用取整后的尺寸反推实际比例，避免行框与页面之间出现累计的 1px 偏差
        double effective = (double)width / pointsW;
        return (width, height, effective);
    }

    /// <summary>
    /// 把渲染图上的像素框（左上原点、y 向下）换算成用户空间包围盒。
    /// </summary>
    public static OcrUserBox ImageBoxToUserSpace(
        double pixelLeft, double pixelTop, double pixelRight, double pixelBottom,
        double scale, double rawWidthPoints, double rawHeightPoints, int rotationQuarter)
    {
        if (scale <= 0)
        {
            return default;
        }

        int rotation = ((rotationQuarter % 4) + 4) % 4;

        // 显示点（除以缩放）按 /Rotate 逆映射回用户空间
        (double x1, double y1) = DisplayToUser(pixelLeft / scale, pixelTop / scale, rawWidthPoints, rawHeightPoints, rotation);
        (double x2, double y2) = DisplayToUser(pixelRight / scale, pixelBottom / scale, rawWidthPoints, rawHeightPoints, rotation);

        return new OcrUserBox(
            Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    private static (double X, double Y) DisplayToUser(
        double dx, double dy, double rawWidth, double rawHeight, int rotation) => rotation switch
    {
        0 => (dx, rawHeight - dy),
        1 => (dy, dx),
        2 => (rawWidth - dx, dy),
        3 => (rawWidth - dy, rawHeight - dx),
        _ => (dx, rawHeight - dy),
    };

    /// <summary>便捷重载：直接使用页面信息（RawWidthPoints/RawHeightPoints/Rotation）。</summary>
    public static OcrUserBox ImageBoxToUserSpace(
        double pixelLeft, double pixelTop, double pixelRight, double pixelBottom,
        double scale, PdfPageInfo page)
        => ImageBoxToUserSpace(
            pixelLeft, pixelTop, pixelRight, pixelBottom, scale,
            page.RawWidthPoints, page.RawHeightPoints, page.Rotation);
}
