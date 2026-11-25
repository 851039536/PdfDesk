using PdfDesk.Pdf;

namespace PdfDesk.Selection;

/// <summary>
/// One text line of a page: a closed character-index range plus its bounding box in
/// PDF page space (origin bottom-left, y increases upward).
/// </summary>
public readonly record struct TextLineBounds(int Start, int End, double Left, double Right, double Bottom, double Top)
{
    public double Height => Top - Bottom;

    /// <summary>Distance from a y coordinate to this line's vertical band; 0 inside it.</summary>
    public double VerticalDistance(double y)
    {
        if (y < Bottom)
        {
            return Bottom - y;
        }

        if (y > Top)
        {
            return y - Top;
        }

        return 0;
    }
}

/// <summary>
/// Per-page character geometry used for pointer hit-testing when selecting text.
/// <para>
/// PDFium's own <c>FPDFText_GetCharIndexAtPos</c> inflates every character box by a fixed
/// 4 pt tolerance and returns the first hit in character order. Line pitch in normal body
/// text is 11–14 pt, so a 4 pt box reaches into the neighbouring line, and a point in the
/// gap between lines misses entirely (the caller then falls back to "first/last character
/// of the page"). Both make a slow drag jump onto other lines. Here the characters are
/// first clustered into lines by their vertical band, then the closest line wins and the
/// closest character inside that line is returned — no fixed tolerance.
/// </para>
/// </summary>
public sealed class PageTextLayout
{
    /// <summary>行高小于这个值时用固定 4 pt 作为容差下限（单字符行、标点行）。</summary>
    private const double MinLineHeight = 4;

    /// <summary>点距离最近一行的垂直距离超过「行高 × 这个系数」就算点在了空白处。</summary>
    private const double BlankSlackFactor = 0.6;

    private readonly PdfCharBox[] _boxes;

    private PageTextLayout(PdfCharBox[] boxes, TextLineBounds[] lines)
    {
        _boxes = boxes;
        Lines = lines;
    }

    public IReadOnlyList<TextLineBounds> Lines { get; }

    public int CharCount => _boxes.Length;

    /// <summary>
    /// Clusters characters into lines. Boxes must be in PDFium character order; ranges of
    /// consecutive lines are contiguous so empty boxes (missing glyphs, some spaces) still
    /// belong to a line even though they carry no geometry.
    /// </summary>
    public static PageTextLayout Build(IReadOnlyList<PdfCharBox> boxes)
    {
        var copy = new PdfCharBox[boxes.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = boxes[i];
        }

        var lines = new List<TextLineBounds>();
        int start = 0;
        bool hasGeometry = false;
        double left = 0;
        double right = 0;
        double bottom = 0;
        double top = 0;

        for (int i = 0; i < copy.Length; i++)
        {
            PdfCharBox box = copy[i];
            if (box.IsEmpty)
            {
                // 没有几何信息的字符：下标仍属于当前行，但不参与行高/行的横向范围。
                continue;
            }

            if (!hasGeometry)
            {
                hasGeometry = true;
                start = i;
                left = box.Left;
                right = box.Right;
                bottom = box.Bottom;
                top = box.Top;
                continue;
            }

            if (OverlapsBand(box, bottom, top))
            {
                left = Math.Min(left, box.Left);
                right = Math.Max(right, box.Right);
                bottom = Math.Min(bottom, box.Bottom);
                top = Math.Max(top, box.Top);
                continue;
            }

            lines.Add(new TextLineBounds(start, i - 1, left, right, bottom, top));
            start = i;
            left = box.Left;
            right = box.Right;
            bottom = box.Bottom;
            top = box.Top;
        }

        if (hasGeometry)
        {
            lines.Add(new TextLineBounds(start, copy.Length - 1, left, right, bottom, top));
        }

        return new PageTextLayout(copy, [.. lines]);
    }

    /// <summary>
    /// Character index under (or nearest to) a page-space point, or -1 when the point is
    /// blank and <paramref name="allowClamp"/> is false. Dragging (allowClamp: true) always
    /// snaps to the nearest line so the selection keeps extending instead of jumping to the
    /// first or last character of the page.
    /// </summary>
    public int FindIndexAt(double x, double y, bool allowClamp)
    {
        if (Lines.Count == 0)
        {
            return -1;
        }

        int bestLine = 0;
        double bestDistance = Lines[0].VerticalDistance(y);
        for (int i = 1; i < Lines.Count; i++)
        {
            double distance = Lines[i].VerticalDistance(y);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestLine = i;
            }
        }

        if (!allowClamp && bestDistance > Math.Max(Lines[bestLine].Height, MinLineHeight) * BlankSlackFactor)
        {
            return -1;
        }

        TextLineBounds line = Lines[bestLine];
        int best = -1;
        double bestGap = double.MaxValue;
        double bestCenter = double.MaxValue;

        for (int i = line.Start; i <= line.End; i++)
        {
            PdfCharBox box = _boxes[i];
            if (box.IsEmpty)
            {
                continue;
            }

            double gap = HorizontalGap(box, x);
            double center = Math.Abs(x - ((box.Left + box.Right) / 2));
            // 落在同一段空隙里的两个字符（点正好在两个字符之间）按「谁的中心更近」决定，
            // 这样贴着字符边缘点击不会莫名其妙跳到前一个字。
            if (gap < bestGap - 1e-6 || (gap <= bestGap + 1e-6 && center < bestCenter))
            {
                bestGap = gap;
                bestCenter = center;
                best = i;
            }
        }

        return best;
    }

    private static bool OverlapsBand(in PdfCharBox box, double bottom, double top)
    {
        double overlap = Math.Min(top, box.Top) - Math.Max(bottom, box.Bottom);
        double minHeight = Math.Min(top - bottom, box.Height);
        if (minHeight <= 0)
        {
            return false;
        }

        // 只按竖直方向聚类：行距紧密时相邻两行会因为升降部略微重叠，
        // 重叠不到较矮一方的一半就不算同一行。
        return overlap >= minHeight * 0.5;
    }

    private static double HorizontalGap(in PdfCharBox box, double x)
    {
        if (x < box.Left)
        {
            return box.Left - x;
        }

        if (x > box.Right)
        {
            return x - box.Right;
        }

        return 0;
    }
}
