using PdfDesk.Pdf;

namespace PdfDesk.Rendering;

public readonly record struct PageRect(int Index, double Left, double Top, double Width, double Height)
{
    public double Bottom => Top + Height;
}

/// <summary>Single-column continuous page layout in DIPs (zoom 1 = 96/72 DIP per point).</summary>
public sealed class PageLayoutEngine
{
    public const double DipPerPointAtZoom1 = 96.0 / 72.0;

    private readonly IReadOnlyList<PdfPageInfo> _pages;
    private double[] _tops = [];
    private double[] _lefts = [];
    private double[] _widths = [];
    private double[] _heights = [];

    public PageLayoutEngine(IReadOnlyList<PdfPageInfo> pages)
    {
        // 保留活引用而不是拷贝：页信息是分块读出来的，拷贝会让补齐后的尺寸永远进不来，
        // 后半部分文档就会按第 1 页的尺寸排版（页间跳动、跳转位置偏）。
        _pages = pages;
        Recalculate();
    }

    public double Zoom { get; private set; } = 1.0;

    public int UserRotation { get; private set; }

    public double GapDip { get; set; } = 12;

    public double PaddingDip { get; set; } = 12;

    public double MaxPageWidth { get; private set; }

    public double TotalHeight { get; private set; }

    public double ContentWidth => MaxPageWidth + PaddingDip * 2;

    public int PageCount => _pages.Count;

    public void Configure(double zoom, int userRotation)
    {
        UserRotation = userRotation & 3;
        Zoom = zoom;
        Recalculate();
    }

    public void Refresh()
    {
        Recalculate();
    }

    public PageRect GetPageRect(int index)
    {
        if ((uint)index >= (uint)_pages.Count)
        {
            return default;
        }

        return new PageRect(index, _lefts[index], _tops[index], _widths[index], _heights[index]);
    }

    public (int First, int Last) GetVisibleRange(double top, double height)
    {
        if (_pages.Count == 0 || height <= 0)
        {
            return (-1, -1);
        }

        double bottom = top + height;
        int first = FirstPageIntersecting(top);
        if (first >= _pages.Count)
        {
            return (_pages.Count - 1, _pages.Count - 1);
        }

        // 视图底边落在哪一页：最后一个 top 早于底边的页。
        // 这里不能拿 FirstPageIntersecting(bottom) - 1 —— 那是「包含底边的那一页 - 1」，
        // 会在视口横跨两页时把下一页整个丢掉（表现为下一页迟迟不出现、中间一片空）。
        int last = LastPageStartingBefore(bottom);
        if (last < first)
        {
            last = first;
        }

        last = Math.Min(last, _pages.Count - 1);
        return (first, last);
    }

    public int GetPageAtOffset(double offset)
    {
        if (_pages.Count == 0)
        {
            return 0;
        }

        int low = 0;
        int high = _pages.Count - 1;
        int result = 0;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            if (_tops[mid] <= offset)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return result;
    }

    public double UnitsPerPoint => Zoom * DipPerPointAtZoom1;

    private int FirstPageIntersecting(double y)
    {
        int low = 0;
        int high = _pages.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (_tops[mid] + _heights[mid] > y)
            {
                high = mid;
            }
            else
            {
                low = mid + 1;
            }
        }

        return low;
    }

    /// <summary>Index of the last page whose top edge is above <paramref name="y"/>; -1 when none.</summary>
    private int LastPageStartingBefore(double y)
    {
        int low = 0;
        int high = _pages.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (_tops[mid] < y)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low - 1;
    }

    private void Recalculate()
    {
        int count = _pages.Count;
        _tops = new double[count];
        _lefts = new double[count];
        _widths = new double[count];
        _heights = new double[count];

        double unitsPerPoint = UnitsPerPoint;
        double maxWidth = 0;
        for (int i = 0; i < count; i++)
        {
            PdfPageInfo page = _pages[i];
            // Page /Rotate is already baked into Width/Height; only the user's
            // additional rotation changes the display box here.
            (double widthPoints, double heightPoints) = PageTransform.RotatedSize(
                page.WidthPoints,
                page.HeightPoints,
                UserRotation);

            _widths[i] = widthPoints * unitsPerPoint;
            _heights[i] = heightPoints * unitsPerPoint;
            maxWidth = Math.Max(maxWidth, _widths[i]);
        }

        MaxPageWidth = maxWidth;

        double y = PaddingDip;
        for (int i = 0; i < count; i++)
        {
            _tops[i] = y;
            _lefts[i] = PaddingDip + (maxWidth - _widths[i]) / 2;
            y += _heights[i] + GapDip;
        }

        TotalHeight = count == 0 ? 0 : y - GapDip + PaddingDip;
    }
}
