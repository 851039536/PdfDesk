namespace PdfDesk.Rendering;

public static class ZoomMath
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 8.0;

    public static double Clamp(double zoom) => Math.Clamp(zoom, MinZoom, MaxZoom);

    public static double FitWidth(double viewportWidthDip, double pageWidthPoints, double paddingDip = 12)
    {
        double widthAtZoom1 = pageWidthPoints * PageLayoutEngine.DipPerPointAtZoom1;
        if (widthAtZoom1 <= 0)
        {
            return 1.0;
        }

        return Clamp((viewportWidthDip - paddingDip * 2) / widthAtZoom1);
    }

    public static double FitPage(double viewportWidthDip, double viewportHeightDip, double pageWidthPoints, double pageHeightPoints, double paddingDip = 12)
    {
        double widthAtZoom1 = pageWidthPoints * PageLayoutEngine.DipPerPointAtZoom1;
        double heightAtZoom1 = pageHeightPoints * PageLayoutEngine.DipPerPointAtZoom1;
        if (widthAtZoom1 <= 0 || heightAtZoom1 <= 0)
        {
            return 1.0;
        }

        double zoom = Math.Min(
            (viewportWidthDip - paddingDip * 2) / widthAtZoom1,
            (viewportHeightDip - paddingDip * 2) / heightAtZoom1);
        return Clamp(zoom);
    }

    /// <summary>
    /// Keeps the content under the cursor stationary while zoom changes.
    /// </summary>
    public static double AnchorOffset(
        double oldOffset,
        double cursorInViewport,
        double oldZoom,
        double newZoom,
        double totalHeight,
        double viewportHeight)
    {
        if (oldZoom <= 0 || totalHeight <= 0)
        {
            return 0;
        }

        double contentPoint = oldOffset + cursorInViewport;
        double scaled = contentPoint * (newZoom / oldZoom);
        double maxOffset = Math.Max(0, totalHeight - viewportHeight);
        return Math.Clamp(scaled - cursorInViewport, 0, maxOffset);
    }

    /// <summary>
    /// Ctrl+= / Ctrl+- 逐级缩放的档位。菜单里的百分比档位定义在 MainWindow.xaml，
    /// 两者用途不同（这里包含 300%/600%/800%，不要求与菜单一致）。
    /// </summary>
    public static double NextPreset(double current, int direction)
    {
        double[] presets = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0, 6.0, 8.0];
        if (direction > 0)
        {
            foreach (double preset in presets)
            {
                if (preset > current + 0.001)
                {
                    return preset;
                }
            }

            return MaxZoom;
        }

        for (int i = presets.Length - 1; i >= 0; i--)
        {
            if (presets[i] < current - 0.001)
            {
                return presets[i];
            }
        }

        return MinZoom;
    }

    /// <summary>
    /// Buckets per device pixel per point. Coarse quantization makes on-screen
    /// tiles resample (visible text blur); 1/1024 keeps the error under 0.05%.
    /// </summary>
    public const int BucketUnitsPerScale = 1024;

    public const int MaxScaleBucket = 65536;

    public static int ScaleBucket(double deviceScale) =>
        Math.Clamp(
            (int)Math.Round(deviceScale * BucketUnitsPerScale),
            1,
            MaxScaleBucket);

    public static double ScaleFromBucket(int bucket) =>
        bucket / (double)BucketUnitsPerScale;
}
