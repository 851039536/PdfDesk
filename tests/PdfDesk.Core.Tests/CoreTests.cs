using PdfDesk.Pdf;
using PdfDesk.Rendering;
using PdfDesk.Selection;
using Xunit;

namespace PdfDesk.Core.Tests;

public class TileCacheTests
{
    [Fact]
    public void EvictsLeastRecentlyUsedWhenOverBudget()
    {
        var cache = new TileCache(budgetBytes: 3 * 40_000);
        var keys = Enumerable.Range(0, 3)
            .Select(i => new TileKey(0, 4, 0, i, 0))
            .ToArray();

        foreach (TileKey key in keys)
        {
            cache.Add(key, new TilePixels(100, 100));
        }

        Assert.True(cache.TryGet(keys[0], out _));

        cache.Add(new TileKey(0, 4, 0, 3, 0), new TilePixels(100, 100));

        Assert.False(cache.TryGet(keys[1], out _));
        Assert.True(cache.TryGet(keys[0], out _));
        Assert.True(cache.Contains(keys[2]));
        Assert.True(cache.Bytes <= cache.BudgetBytes);
    }

    [Fact]
    public void ContainsDoesNotAffectLruOrder()
    {
        var cache = new TileCache(budgetBytes: 2 * 40_000);
        var first = new TileKey(0, 4, 0, 0, 0);
        var second = new TileKey(0, 4, 0, 1, 0);
        cache.Add(first, new TilePixels(100, 100));
        cache.Add(second, new TilePixels(100, 100));

        Assert.True(cache.Contains(first));

        cache.Add(new TileKey(0, 4, 0, 2, 0), new TilePixels(100, 100));

        Assert.False(cache.Contains(first));
        Assert.True(cache.Contains(second));
    }
}

public class RenderQueueTests
{
    [Fact]
    public void DequeuesByPriorityThenFifo()
    {
        var queue = new RenderQueue();
        var prefetch = Request(4, 0);
        var visible = Request(0, 1);
        var adjacent = Request(2, 2);
        queue.Enqueue(prefetch);
        queue.Enqueue(visible);
        queue.Enqueue(adjacent);

        Assert.Equal(3, queue.Count);
        Assert.True(queue.TryDequeue(out TileRequest first));
        Assert.Equal(visible.Key.PageIndex, first.Key.PageIndex);
        Assert.True(queue.TryDequeue(out TileRequest second));
        Assert.Equal(adjacent.Key.PageIndex, second.Key.PageIndex);
        Assert.True(queue.TryDequeue(out TileRequest third));
        Assert.Equal(prefetch.Key.PageIndex, third.Key.PageIndex);
    }

    private static TileRequest Request(int priority, int page) =>
        new(new TileKey(page, 4, 0, 0, 0), 0, priority, 1);
}

public class PageLayoutTests
{
    private static readonly PdfPageInfo[] Pages =
    [
        new(0, 612, 792, 0, "1"),
        new(1, 792, 612, 1, "2"),
    ];

    [Fact]
    public void ComputesTopsAndTotalHeight()
    {
        var layout = new PageLayoutEngine(Pages) { PaddingDip = 12, GapDip = 12 };
        layout.Configure(1.0, 0);

        PageRect first = layout.GetPageRect(0);
        PageRect second = layout.GetPageRect(1);

        Assert.Equal(12, first.Top, 3);
        Assert.Equal(792 * 96.0 / 72.0, first.Height, 3);
        Assert.Equal(first.Top + first.Height + 12, second.Top, 3);
        Assert.Equal(second.Top + second.Height + 12, layout.TotalHeight, 3);
        Assert.Equal(792 * 96.0 / 72.0, second.Width, 3);
    }

    [Fact]
    public void VisibleRangeAndPageLookup()
    {
        var layout = new PageLayoutEngine(Pages) { PaddingDip = 0, GapDip = 0 };
        layout.Configure(1.0, 0);

        (int first, int last) = layout.GetVisibleRange(0, 100);
        Assert.Equal((0, 0), (first, last));

        PageRect second = layout.GetPageRect(1);
        (first, last) = layout.GetVisibleRange(second.Top + 10, 100);
        Assert.Equal((1, 1), (first, last));
        Assert.Equal(1, layout.GetPageAtOffset(second.Top + 10));
    }

    [Fact]
    public void VisibleRangeKeepsNextPageWhenViewportStraddlesPages()
    {
        var layout = new PageLayoutEngine(Pages) { PaddingDip = 0, GapDip = 0 };
        layout.Configure(1.0, 0);

        PageRect first = layout.GetPageRect(0);
        PageRect second = layout.GetPageRect(1);

        // 视口尾段在第一页、头部已进入第二页：两页都必须算可见，
        // 否则滚到页尾时下一页整个不画，中间只剩背景色。
        (int firstIndex, int lastIndex) = layout.GetVisibleRange(first.Bottom - 200, 400);
        Assert.Equal(0, firstIndex);
        Assert.Equal(1, lastIndex);
    }

    [Fact]
    public void VisibleRangeDoesNotIncludePageWhoseTopIsExactlyAtViewportBottom()
    {
        var layout = new PageLayoutEngine(Pages) { PaddingDip = 0, GapDip = 40 };
        layout.Configure(1.0, 0);

        PageRect first = layout.GetPageRect(0);
        PageRect second = layout.GetPageRect(1);
        Assert.Equal(first.Bottom + 40, second.Top, 3);

        // 视口底边正好落在第二页顶边：第二页还不可见，不该被排进绘制/渲染队列。
        (int firstIndex, int lastIndex) = layout.GetVisibleRange(second.Top - 300, 300);
        Assert.Equal(0, firstIndex);
        Assert.Equal(0, lastIndex);

        // 再往下 1 DIP，第二页进入视口。
        (firstIndex, lastIndex) = layout.GetVisibleRange(second.Top - 300, 301);
        Assert.Equal(0, firstIndex);
        Assert.Equal(1, lastIndex);
    }

    [Fact]
    public void VisibleRangeAtDocumentEndStaysOnLastPage()
    {
        var layout = new PageLayoutEngine(Pages) { PaddingDip = 0, GapDip = 0 };
        layout.Configure(1.0, 0);

        (int first, int last) = layout.GetVisibleRange(layout.TotalHeight, 600);
        Assert.Equal((1, 1), (first, last));
    }

    [Fact]
    public void RefreshPicksUpPageSizesLoadedLater()
    {
        var pages = new List<PdfPageInfo>
        {
            new(0, 612, 792, 0, "1"),
            new(1, 612, 792, 0, "2"),
        };
        var layout = new PageLayoutEngine(pages) { PaddingDip = 0, GapDip = 0 };
        layout.Configure(1.0, 0);

        // 分块加载：第 2 页真实尺寸是横向，占位时按第 1 页的尺寸排。
        pages[1] = new PdfPageInfo(1, 792, 612, 0, "2");
        layout.Refresh();

        PageRect second = layout.GetPageRect(1);
        Assert.Equal(792 * 96.0 / 72.0, second.Width, 3);
        Assert.Equal(612 * 96.0 / 72.0, second.Height, 3);
    }

    [Fact]
    public void UserRotationSwapsDimensions()
    {
        var layout = new PageLayoutEngine(Pages) { PaddingDip = 0, GapDip = 0 };
        layout.Configure(1.0, 1);

        PageRect first = layout.GetPageRect(0);
        Assert.Equal(792 * 96.0 / 72.0, first.Width, 3);
        Assert.Equal(612 * 96.0 / 72.0, first.Height, 3);
    }
}

public class ZoomMathTests
{
    [Fact]
    public void AnchorOffsetKeepsPointUnderCursor()
    {
        double offset = ZoomMath.AnchorOffset(100, 50, 1.0, 2.0, 5000, 1000);
        Assert.Equal(250, offset, 3);
    }

    [Fact]
    public void AnchorOffsetClampsToContent()
    {
        Assert.Equal(0, ZoomMath.AnchorOffset(0, 0, 2.0, 1.0, 100, 1000), 3);
    }

    [Fact]
    public void FitWidthFitsViewportMinusPadding()
    {
        double zoom = ZoomMath.FitWidth(1000, 612, 12);
        Assert.Equal((1000 - 24) / (612 * 96.0 / 72.0), zoom, 3);
    }

    [Fact]
    public void NextPresetSteps()
    {
        Assert.Equal(1.25, ZoomMath.NextPreset(1.0, 1), 3);
        Assert.Equal(0.75, ZoomMath.NextPreset(1.0, -1), 3);
    }
}

public class PageTransformTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ViewToPageRoundTrips(int rotation)
    {
        const double width = 612;
        const double height = 792;
        const double units = 1.8;

        (double viewX, double viewY) = PageTransform.PageToView(123, 456, width, height, rotation, units);
        (double pageX, double pageY) = PageTransform.ViewToPage(viewX, viewY, width, height, rotation, units);

        Assert.Equal(123, pageX, 6);
        Assert.Equal(456, pageY, 6);
    }
}

public class TileGridTests
{
    [Fact]
    public void SplitsPageIntoDevicePixelTiles()
    {
        // 1000×300 点 @scale 1，1 DIP/点：横向两张瓦片、纵向一张。
        TileGrid grid = TileGrid.For(1000, 300, ZoomMath.BucketUnitsPerScale, 1.0);

        Assert.Equal(2, grid.Columns);
        Assert.Equal(1, grid.Rows);
        Assert.Equal(1.0, grid.DipPerTilePixel, 6);
        Assert.Equal(TileRenderer.TileSize, grid.DipPerTile, 6);
    }

    [Fact]
    public void PlaceholderScaleFitsPageIntoSingleTile()
    {
        int bucket = ZoomMath.ScaleBucket(TileRenderer.TileSize / 1000.0);
        TileGrid grid = TileGrid.For(1000, 300, bucket, 1.0);

        Assert.Equal(1, grid.Columns);
        Assert.Equal(1, grid.Rows);
    }

    [Fact]
    public void DipPerTileFollowsZoom()
    {
        TileGrid grid = TileGrid.For(1000, 300, ZoomMath.BucketUnitsPerScale, 2.0);

        Assert.Equal(2.0, grid.DipPerTilePixel, 6);
        Assert.Equal(TileRenderer.TileSize * 2.0, grid.DipPerTile, 6);
    }
}

public class PageRotationTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 1)]
    [InlineData(0, 1, 1)]
    [InlineData(3, 1, 0)]
    [InlineData(2, 3, 1)]
    public void TotalRotationWrapsQuarterTurns(int pageRotation, int userRotation, int expected)
    {
        var page = new PdfPageInfo(0, 612, 792, pageRotation, null);

        Assert.Equal(expected, page.TotalRotation(userRotation));
    }
}

public class SelectionRangeTests
{
    private static int[] Counts(params int[] counts) => counts;

    [Fact]
    public void SamePageSelectsInclusiveRange()
    {
        IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(0, 10, 0, 4, _ => 100);

        SelectionSpan span = Assert.Single(spans);
        Assert.Equal(new SelectionSpan(0, 4, 7), span);
    }

    [Fact]
    public void ForwardMultiPageSelectionIncludesFullMiddlePages()
    {
        int[] counts = Counts(100, 50, 80);

        IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(0, 90, 2, 9, p => counts[p]);

        Assert.Equal(3, spans.Count);
        Assert.Equal(new SelectionSpan(0, 90, 10), spans[0]);
        Assert.Equal(new SelectionSpan(1, 0, 50), spans[1]);
        Assert.Equal(new SelectionSpan(2, 0, 10), spans[2]);
    }

    [Fact]
    public void BackwardSelectionNormalizesToReadingOrder()
    {
        int[] counts = Counts(100, 50, 80);

        IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(2, 9, 0, 90, p => counts[p]);

        Assert.Equal(3, spans.Count);
        Assert.Equal(0, spans[0].PageIndex);
        Assert.Equal(90, spans[0].Start);
        Assert.Equal(2, spans[^1].PageIndex);
        Assert.Equal(10, spans[^1].Count);
    }

    [Fact]
    public void HugeSelectionIsCappedToMaxPages()
    {
        IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(0, 0, 500, 5, _ => 10, maxPages: 100);

        Assert.True(spans.Count <= 101);
        Assert.Equal(500, spans[^1].PageIndex);
    }

    [Fact]
    public void EmptyPagesProduceNoSpan()
    {
        IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(0, 0, 0, 0, _ => 0);
        Assert.Empty(spans);
    }
}

public class SelectionWordTests
{
    private const string Sentence = "Second line for search";

    private static (int Start, int Count) Expand(string text, int index)
    {
        return SelectionRange.ExpandToWord(i => text[i], text.Length, index);
    }

    [Fact]
    public void SelectsWordAroundIndex()
    {
        (int start, int count) = Expand(Sentence, 18);

        Assert.Equal(16, start);
        Assert.Equal(6, count);
        Assert.Equal("search", Sentence.Substring(start, count));
    }

    [Fact]
    public void KeepsUnderscoreInsideWord()
    {
        const string text = "pdf_desk v2";
        (int start, int count) = Expand(text, 3);

        Assert.Equal(0, start);
        Assert.Equal(8, count);
    }

    [Fact]
    public void CjkRunSelectsAsOneWord()
    {
        const string text = "中文测试 A";
        (int start, int count) = Expand(text, 2);

        Assert.Equal(0, start);
        Assert.Equal(4, count);
    }

    [Fact]
    public void WhitespaceSelectsItself()
    {
        (int start, int count) = Expand("a b", 1);

        Assert.Equal(1, start);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void OutOfRangeSelectsNothing(int index)
    {
        (int start, int count) = Expand("abcd", index);

        Assert.Equal(0, start);
        Assert.Equal(0, count);
    }
}

public class PageTextLayoutTests
{
    /// <summary>一个字符盒：给左下角、宽度和（默认 12pt 的）行高。</summary>
    private static PdfCharBox Box(int index, double left, double bottom, double width = 10, double height = 12)
    {
        return new PdfCharBox(index, left, bottom, left + width, bottom + height);
    }

    /// <summary>两行，每行 10 个字符；行 1 在 y=700..712，行 2 在 y=680..692。</summary>
    private static List<PdfCharBox> TwoLines()
    {
        var boxes = new List<PdfCharBox>();
        for (int i = 0; i < 10; i++)
        {
            boxes.Add(Box(i, 100 + (i * 10), 700));
        }

        for (int i = 0; i < 10; i++)
        {
            boxes.Add(Box(10 + i, 100 + (i * 10), 680));
        }

        return boxes;
    }

    [Fact]
    public void ClustersCharactersIntoLinesByVerticalBand()
    {
        PageTextLayout layout = PageTextLayout.Build(TwoLines());

        Assert.Equal(2, layout.Lines.Count);
        Assert.Equal(new TextLineBounds(0, 9, 100, 200, 700, 712), layout.Lines[0]);
        Assert.Equal(new TextLineBounds(10, 19, 100, 200, 680, 692), layout.Lines[1]);
    }

    [Fact]
    public void PointInsideCharacterReturnsThatCharacter()
    {
        PageTextLayout layout = PageTextLayout.Build(TwoLines());

        // 字符 3 的 x 范围是 130..140。
        Assert.Equal(3, layout.FindIndexAt(133, 706, allowClamp: false));
        // 行 2 的字符 12 的 x 范围是 120..130。
        Assert.Equal(12, layout.FindIndexAt(128, 686, allowClamp: false));
    }

    [Fact]
    public void PointInLineGapStaysOnTheCloserLine()
    {
        PageTextLayout layout = PageTextLayout.Build(TwoLines());

        // y=698：离行 1 底边 2pt，离行 2 顶边 6pt。旧实现用 4pt 容差会把行 1 算进来。
        int hit = layout.FindIndexAt(133, 698, allowClamp: true);

        Assert.InRange(hit, 0, 9);
        Assert.Equal(3, hit);
    }

    [Fact]
    public void DraggingPastLineEndStaysOnThatLine()
    {
        PageTextLayout layout = PageTextLayout.Build(TwoLines());

        // 行 1 末端以外：应停在行 1 的最后一个字符，而不是跳成页末的字符 19。
        Assert.Equal(9, layout.FindIndexAt(1000, 706, allowClamp: true));
        // 行 1 起点左侧：停在行 1 的第一个字符。
        Assert.Equal(0, layout.FindIndexAt(-50, 706, allowClamp: true));
    }

    [Fact]
    public void BlankMarginMissesWhenClickingButClampsWhenDragging()
    {
        PageTextLayout layout = PageTextLayout.Build(TwoLines());

        // 页面下部空白：点击不应该在这里起选（旧实现会把锚点拉到页首字符）。
        Assert.Equal(-1, layout.FindIndexAt(150, 300, allowClamp: false));
        // 拖选经过空白：吸附到最近的一行，选区继续延伸。
        Assert.InRange(layout.FindIndexAt(150, 300, allowClamp: true), 10, 19);
    }

    [Fact]
    public void EmptyCharacterBoxesAreSkippedButStayInTheLine()
    {
        var boxes = new List<PdfCharBox>
        {
            Box(0, 100, 700),
            default,            // 没有几何信息的字符（1）
            Box(2, 140, 700),
        };

        PageTextLayout layout = PageTextLayout.Build(boxes);

        TextLineBounds line = Assert.Single(layout.Lines);
        Assert.Equal(0, line.Start);
        Assert.Equal(2, line.End);
        Assert.Equal(2, layout.FindIndexAt(142, 706, allowClamp: false));
        Assert.Equal(0, layout.FindIndexAt(102, 706, allowClamp: false));
    }

    [Fact]
    public void SlightDescenderOverlapDoesNotMergeAdjacentLines()
    {
        var boxes = new List<PdfCharBox>
        {
            Box(0, 100, 700),
            Box(1, 110, 690), // 底边比上一行低 10pt，但只重叠 2pt
        };

        Assert.Equal(2, PageTextLayout.Build(boxes).Lines.Count);
    }

    [Fact]
    public void SuperscriptInsideLineBandJoinsTheLine()
    {
        var boxes = new List<PdfCharBox>
        {
            Box(0, 100, 700),
            Box(1, 110, 703, width: 4, height: 6), // 上标：完全落在同一竖直带内
        };

        TextLineBounds line = Assert.Single(PageTextLayout.Build(boxes).Lines);
        Assert.Equal(1, line.End);
    }

    [Fact]
    public void PageWithoutTextHasNoLinesAndNoHit()
    {
        PageTextLayout layout = PageTextLayout.Build([]);

        Assert.Empty(layout.Lines);
        Assert.Equal(-1, layout.FindIndexAt(100, 700, allowClamp: true));
    }
}

public class LinkHitTestTests
{
    private static PdfLink Link(double left, double bottom, double right, double top, string? uri = null)
    {
        return new PdfLink(left, bottom, right, top, -1, 0, uri);
    }

    [Fact]
    public void FindsLinkUnderPoint()
    {
        var links = new List<PdfLink> { Link(72, 620, 300, 652, "https://example.com") };

        PdfLink? hit = PdfLink.FindAt(links, 100, 640);

        Assert.NotNull(hit);
        Assert.Equal("https://example.com", hit!.Value.Uri);
    }

    [Fact]
    public void PointOutsideLinkMisses()
    {
        var links = new List<PdfLink> { Link(72, 620, 300, 652) };

        Assert.Null(PdfLink.FindAt(links, 400, 640));
        Assert.Null(PdfLink.FindAt(links, 100, 700));
    }

    [Fact]
    public void OverlappingLinksReturnTopmost()
    {
        var lower = Link(0, 0, 100, 100, "lower");
        var upper = Link(20, 20, 80, 80, "upper");
        var links = new List<PdfLink> { lower, upper };

        // 后枚举的在上层，应命中 upper。
        Assert.Equal("upper", PdfLink.FindAt(links, 50, 50)!.Value.Uri);
        // 只落在下层区域时命中下层。
        Assert.Equal("lower", PdfLink.FindAt(links, 10, 10)!.Value.Uri);
    }

    [Fact]
    public void DegenerateRectNeverMatches()
    {
        var links = new List<PdfLink> { Link(100, 100, 100, 100) };

        Assert.False(links[0].HasArea);
        Assert.Null(PdfLink.FindAt(links, 100, 100));
    }
}
