using PdfDesk.Interop;
using PdfDesk.Pdf;

namespace PdfDesk.Rendering;

/// <summary>Renders tiles for one document handle. Instances are thread-affine.</summary>
public sealed class TileRenderer : IDisposable
{
    public const int TileSize = 512;

    /// <summary>
    /// 单边最多光栅化多少设备像素。超过则拒绝渲染，调用方会把请求记为不可渲染，
    /// 避免为超大页面分配上百 MB 的位图。文档打开时按这个上限压低缩放档位。
    /// </summary>
    public const int MaxRenderPixelsPerSide = 16000;

    private const int MaxCachedPages = 8;

    private readonly Dictionary<int, IntPtr> _pages = new();
    private readonly LinkedList<int> _pageLru = new();
    private bool _disposed;

    public TilePixels? Render(PdfDocument document, TileRequest request)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        document.EnsureOwnerThread();

        lock (PdfiumGate.Sync)
        {
            return RenderLocked(document, request);
        }
    }

    private TilePixels? RenderLocked(PdfDocument document, TileRequest request)
    {
        int pageIndex = request.Key.PageIndex;
        if ((uint)pageIndex >= (uint)document.PageCount)
        {
            return null;
        }

        IntPtr page = GetPage(document, pageIndex);
        if (page == IntPtr.Zero)
        {
            return null;
        }

        PdfPageInfo info = document.Pages[pageIndex];
        int rotation = request.Key.RotationQuarter & 3;
        int userRotation = (rotation - info.Rotation) & 3;
        float scale = request.Key.Scale;

        (double rotatedWidth, double rotatedHeight) = PageTransform.RotatedSize(
            info.WidthPoints,
            info.HeightPoints,
            userRotation);

        int fullWidth = (int)Math.Ceiling(rotatedWidth * scale);
        int fullHeight = (int)Math.Ceiling(rotatedHeight * scale);
        if (fullWidth > MaxRenderPixelsPerSide || fullHeight > MaxRenderPixelsPerSide)
        {
            return null;
        }
        int left = request.Key.TileX * TileSize;
        int top = request.Key.TileY * TileSize;
        int width = Math.Min(TileSize, fullWidth - left);
        int height = Math.Min(TileSize, fullHeight - top);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var pixels = new TilePixels(width, height);
        RenderTrace.Write(
            $"tile page={pageIndex} prio={request.Priority} bucket={request.Key.ScaleBucket} scale={scale:F4} " +
            $"full={fullWidth}x{fullHeight} tile=({left},{top}) clip={width}x{height} page=0x{page.ToInt64():X}");
        unsafe
        {
            fixed (byte* buffer = pixels.Buffer)
            {
                IntPtr bitmap = PdfiumNative.BitmapCreateEx(
                    width,
                    height,
                    PdfiumNative.FPDFBitmap_BGRA,
                    (IntPtr)buffer,
                    pixels.Stride);

                if (bitmap == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    PdfiumNative.BitmapFillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);

                    // PDFium fits the whole (rotated) page into the given size and
                    // clips to the bitmap, so negative start offsets select a tile.
                    // This path is also how FPDF_RenderPage is specified and avoids
                    // the ambiguous matrix/clip coordinate conventions.
                    PdfiumNative.RenderPageBitmap(
                        bitmap,
                        page,
                        -left,
                        -top,
                        fullWidth,
                        fullHeight,
                        userRotation,
                        PdfiumNative.RenderAnnot | PdfiumNative.RenderLimitedImageCache);
                    RenderTrace.Write($"tile done page={pageIndex} clip={width}x{height}");
                }
                finally
                {
                    PdfiumNative.BitmapDestroy(bitmap);
                }
            }
        }

        return pixels;
    }

    public TilePixels? RenderWholePage(PdfDocument document, int pageIndex, int widthPx, int heightPx)
    {
        lock (PdfiumGate.Sync)
        {
            return RenderWholePageLocked(document, pageIndex, widthPx, heightPx);
        }
    }

    private TilePixels? RenderWholePageLocked(PdfDocument document, int pageIndex, int widthPx, int heightPx)
    {
        if ((uint)pageIndex >= (uint)document.PageCount)
        {
            return null;
        }

        IntPtr page = GetPage(document, pageIndex);
        if (page == IntPtr.Zero)
        {
            return null;
        }

        var pixels = new TilePixels(widthPx, heightPx);
        RenderTrace.Write($"whole page={pageIndex} size={widthPx}x{heightPx} page=0x{page.ToInt64():X}");
        unsafe
        {
            fixed (byte* buffer = pixels.Buffer)
            {
                IntPtr bitmap = PdfiumNative.BitmapCreateEx(
                    widthPx,
                    heightPx,
                    PdfiumNative.FPDFBitmap_BGRA,
                    (IntPtr)buffer,
                    pixels.Stride);
                if (bitmap == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    PdfiumNative.BitmapFillRect(bitmap, 0, 0, widthPx, heightPx, 0xFFFFFFFF);
                    PdfiumNative.RenderPageBitmap(
                        bitmap,
                        page,
                        0,
                        0,
                        widthPx,
                        heightPx,
                        0,
                        PdfiumNative.RenderAnnot | PdfiumNative.RenderLimitedImageCache);
                }
                finally
                {
                    PdfiumNative.BitmapDestroy(bitmap);
                }
            }
        }

        return pixels;
    }

    private IntPtr GetPage(PdfDocument document, int index)
    {
        if (_pages.TryGetValue(index, out IntPtr cached))
        {
            _pageLru.Remove(index);
            _pageLru.AddFirst(index);
            return cached;
        }

        IntPtr page = document.LoadPageHandle(index);
        if (page == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        _pages[index] = page;
        _pageLru.AddFirst(index);

        while (_pages.Count > MaxCachedPages)
        {
            int evict = _pageLru.Last!.Value;
            _pageLru.RemoveLast();
            if (_pages.Remove(evict, out IntPtr handle))
            {
                PdfDocument.ClosePageHandle(handle);
            }
        }

        return page;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (IntPtr page in _pages.Values)
        {
            PdfDocument.ClosePageHandle(page);
        }

        _pages.Clear();
        _pageLru.Clear();
    }
}
