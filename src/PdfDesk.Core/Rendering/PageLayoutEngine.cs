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

    private readonly PdfPageInfo[] _pages;
    private double[] _tops = [];
    private double[] _lefts = [];
    private double[] _widths = [];
    private double[] _heights = [];

    public PageLayoutEngine(IReadOnlyList<PdfPageInfo> pages)
    {
        _pages = pages.ToArray();
        Recalculate();
    }

    public double Zoom { get; private set; } = 1.0;

    public int UserRotation { get; private set; }

    public double GapDip { get; set; } = 12;

    public double PaddingDip { get; set; } = 12;

    public double MaxPageWidth { get; private set; }

    public double TotalHeight { get; private set; }

    public double ContentWidth => MaxPageWidth + PaddingDip * 2;

    public int PageCount => _pages.Length;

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
        if ((uint)index >= (uint)_pages.Length)
        {
            return default;
        }

        return new PageRect(index, _lefts[index], _tops[index], _widths[index], _heights[index]);
    }

    public (int First, int Last) GetVisibleRange(double top, double height)
    {
        if (_pages.Length == 0 || height <= 0)
        {
            return (-1, -1);
        }

        double bottom = top + height;
        int first = FirstPageIntersecting(top);
        int last = FirstPageIntersecting(bottom) - 1;
        if (first >= _pages.Length)
        {
            return (_pages.Length - 1, _pages.Length - 1);
        }

        if (last < first)
        {
            last = first;
        }

        last = Math.Min(last, _pages.Length - 1);
        return (first, last);
    }

    public int GetPageAtOffset(double offset)
    {
        if (_pages.Length == 0)
        {
            return 0;
        }

        int low = 0;
        int high = _pages.Length - 1;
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
        int high = _pages.Length;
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

    private void Recalculate()
    {
        int count = _pages.Length;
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
