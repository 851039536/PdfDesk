using PdfDesk.Pdf;
using PdfDesk.Rendering;
using PdfDesk.Selection;
using Xunit;

namespace PdfDesk.Integration.Tests;

public sealed class PdfiumIntegrationTests
{
    [Fact]
    public void OpensDocumentWithRotation()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);

            Assert.Equal(2, document.PageCount);
            Assert.Equal(0, document.Pages[0].Rotation);
            Assert.Equal(1, document.Pages[1].Rotation);
            // FPDF_GetPageSizeByIndexF already applies /Rotate, so these are display points.
            Assert.Equal(792, document.Pages[1].WidthPoints, 1);
            Assert.Equal(612, document.Pages[1].HeightPoints, 1);
            Assert.Equal(792, document.Pages[1].DisplayWidthPoints, 1);
            Assert.Equal(612, document.Pages[1].DisplayHeightPoints, 1);
            Assert.Equal(612, document.Pages[1].RawWidthPoints, 1);
            Assert.Equal(792, document.Pages[1].RawHeightPoints, 1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LazyOpenMatchesFullOpenAfterLoadingPageInfos()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument full = PdfDocument.Open(path);
            using PdfDocument lazy = PdfDocument.OpenLazy(path);

            Assert.Equal(full.PageCount, lazy.PageCount);
            Assert.False(lazy.PageInfosComplete);

            int loaded = full.PageCount > 0 ? 1 : 0; // 第 1 页在头部阶段已读
            while (!lazy.PageInfosComplete)
            {
                loaded += lazy.LoadPageInfos(1);
            }

            Assert.Equal(full.PageCount, loaded);
            for (int i = 0; i < full.PageCount; i++)
            {
                Assert.Equal(full.Pages[i].WidthPoints, lazy.Pages[i].WidthPoints);
                Assert.Equal(full.Pages[i].HeightPoints, lazy.Pages[i].HeightPoints);
                Assert.Equal(full.Pages[i].Rotation, lazy.Pages[i].Rotation);
                Assert.Equal(full.Pages[i].Label, lazy.Pages[i].Label);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExtractsTextAndFindsMatches()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using PdfTextPage textPage = document.CreateTextPage(0);

            string text = textPage.GetText();
            Assert.Contains("Hello PdfDesk", text);

            IReadOnlyList<PdfTextMatch> matches = textPage.Find("search");
            Assert.Single(matches);

            PdfTextMatch match = matches[0];
            string found = textPage.GetText(match.CharIndex, match.CharCount);
            Assert.Equal("search", found, ignoreCase: true);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SearchRespectsCaseAndWholeWordFlags()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using PdfTextPage textPage = document.CreateTextPage(0);

            // 文本是 "Hello PdfDesk 2026"：全大写的 PDF 只在忽略大小写时命中。
            Assert.Empty(textPage.Find("PDF", matchCase: true));
            Assert.Single(textPage.Find("PDF", matchCase: false));

            // 整词匹配排除 "search" 之外的 "sear" 片段。
            Assert.Empty(textPage.Find("sear", wholeWord: true));
            Assert.Single(textPage.Find("sear", wholeWord: false));
            Assert.Single(textPage.Find("search", wholeWord: true));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CharBoxUsesPdfPageCoordinates()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using PdfTextPage textPage = document.CreateTextPage(0);

            PdfCharBox box = default;
            for (int i = 0; i < Math.Min(textPage.CharCount, 40); i++)
            {
                PdfCharBox candidate = textPage.GetCharBox(i);
                if (!candidate.IsEmpty)
                {
                    box = candidate;
                    break;
                }
            }

            Assert.False(box.IsEmpty);

            // Text is drawn at y=700pt near the top of a 792pt page. In PDF page
            // coordinates (origin bottom-left) the box must sit in the upper half.
            Assert.True(box.Top > 400, $"expected y-up page coordinates, box={box}");
            Assert.True(box.Top > box.Bottom, $"expected top above bottom, box={box}");
            Assert.InRange(box.Left, 60, 90);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SelectionCoordinatesRoundTripThroughHitTest()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using PdfTextPage textPage = document.CreateTextPage(0);
            PdfPageInfo page = document.Pages[0];

            PdfCharBox box = default;
            for (int i = 0; i < Math.Min(textPage.CharCount, 40); i++)
            {
                PdfCharBox candidate = textPage.GetCharBox(i);
                if (!candidate.IsEmpty)
                {
                    box = candidate;
                    break;
                }
            }

            Assert.False(box.IsEmpty);
            const double unitsPerPoint = 1.5;
            double centerX = (box.Left + box.Right) / 2;
            double centerY = (box.Bottom + box.Top) / 2;
            (double viewX, double viewY) = PageTransform.PageToView(
                centerX, centerY, page.RawWidthPoints, page.RawHeightPoints, page.Rotation, unitsPerPoint);
            (double pageX, double pageY) = PageTransform.ViewToPage(
                viewX, viewY, page.RawWidthPoints, page.RawHeightPoints, page.Rotation, unitsPerPoint);

            int hit = textPage.GetCharIndexAt(pageX, pageY, tolerance: 4);
            Assert.True(hit >= 0, $"hit test failed at page point {pageX},{pageY}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LayoutHitTestKeepsTheDragOnTheLineUnderTheCursor()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using PdfTextPage textPage = document.CreateTextPage(0);
            var boxes = new PdfCharBox[textPage.CharCount];
            for (int i = 0; i < boxes.Length; i++)
            {
                boxes[i] = textPage.GetCharBox(i);
            }

            PageTextLayout layout = PageTextLayout.Build(boxes);

            // fixture 的两行文字：24pt 在 y=700，18pt 在 y=650。
            Assert.Equal(2, layout.Lines.Count);
            TextLineBounds first = layout.Lines[0];
            TextLineBounds second = layout.Lines[1];
            Assert.True(first.End < second.Start, $"lines overlap: {first} / {second}");

            // 两行之间的空白（第二行上方 1pt）：拖选必须留在第二行，不能落到上一行。
            double betweenX = (second.Left + second.Right) / 2;
            Assert.InRange(layout.FindIndexAt(betweenX, second.Top + 1, allowClamp: true), second.Start, second.End);

            // 第一行最后一个字符右侧很远处：仍留在第一行，而不是跳成整页最后一个字符。
            Assert.InRange(
                layout.FindIndexAt(first.Right + 50, (first.Bottom + first.Top) / 2, allowClamp: true),
                first.Start,
                first.End);

            // 页面下部大片空白：点击不在这里起选。
            Assert.Equal(-1, layout.FindIndexAt(betweenX, 100, allowClamp: false));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OpensPasswordProtectedPdf()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "encrypted.pdf");
        Assert.True(File.Exists(path), path);

        PdfiumException missingPassword = Assert.Throws<PdfiumException>(() => PdfDocument.Open(path));
        Assert.True(missingPassword.IsPasswordError, missingPassword.Message);

        PdfiumException wrongPassword = Assert.Throws<PdfiumException>(() => PdfDocument.Open(path, "wrong"));
        Assert.True(wrongPassword.IsPasswordError, wrongPassword.Message);

        using PdfDocument document = PdfDocument.Open(path, "secret");
        Assert.Equal(2, document.PageCount);
        using PdfTextPage textPage = document.CreateTextPage(0);
        Assert.Contains("Hello PdfDesk", textPage.GetText());

        using var renderer = new TileRenderer();
        var request = new TileRequest(new TileKey(0, 1024, 0, 0, 0), 0, 0, 1);
        Assert.True(CountNonWhitePixels(renderer.Render(document, request)) > 50);
    }

    [Fact]
    public void CrossPageSelectionBuildsOrderedText()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using PdfTextPage page0 = document.CreateTextPage(0);
            using PdfTextPage page1 = document.CreateTextPage(1);

            int[] counts = [page0.CharCount, page1.CharCount];
            IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(
                anchorPage: 0,
                anchorIndex: Math.Max(0, page0.CharCount - 5),
                targetPage: 1,
                targetIndex: 5,
                page => counts[page]);

            string text = SelectionTextBuilder.Build(spans, page => page == 0 ? page0 : page1);

            Assert.Contains("\n", text);
            string tail = page0.GetText(page0.CharCount - 5, 5).TrimEnd('\r', '\n');
            string head = page1.GetText(0, 6).TrimEnd('\r', '\n');
            Assert.StartsWith(tail, text);
            Assert.EndsWith(head, text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsOutline()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);

            IReadOnlyList<PdfOutlineNode> outline = document.GetOutline();

            PdfOutlineNode node = Assert.Single(outline);
            Assert.Equal("Chapter One", node.Title);
            Assert.Equal(0, node.PageIndex);
            Assert.Empty(node.Children);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RendersThumbnailSizedPage()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using var renderer = new TileRenderer();
            // Bucket 256 = 0.25 px/pt -> 153 px wide for a 612 pt page.
            var request = new TileRequest(new TileKey(0, 256, 0, 0, 0), 0, RenderPriority.Thumbnail, 1);

            TilePixels? pixels = renderer.Render(document, request);

            Assert.NotNull(pixels);
            Assert.InRange(pixels.Width, 150, 155);
            Assert.True(CountNonWhitePixels(pixels) > 10);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RendersNonBlankTile()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using var renderer = new TileRenderer();
            var request = new TileRequest(new TileKey(0, 1024, 0, 0, 0), 0, RenderPriority.VisibleTile, 1);

            TilePixels? pixels = renderer.Render(document, request);

            Assert.NotNull(pixels);
            Assert.True(pixels.Width > 0 && pixels.Height > 0);
            int nonWhite = CountNonWhitePixels(pixels);
            Assert.True(nonWhite > 50, $"tile appears blank (non-white={nonWhite})");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RendersWholePageWithReferenceApi()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using var renderer = new TileRenderer();

            TilePixels? pixels = renderer.RenderWholePage(document, 0, 612, 792);

            Assert.NotNull(pixels);
            int nonWhite = CountNonWhitePixels(pixels);
            Assert.True(nonWhite > 50, $"reference render appears blank (non-white={nonWhite})");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RendersRotatedPageNonBlank()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using var renderer = new TileRenderer();
            int nonWhite = 0;
            for (int column = 0; column < 2; column++)
            {
                int rotation = document.Pages[1].Rotation;
                var request = new TileRequest(new TileKey(1, 1024, rotation, column, 0), 0, RenderPriority.VisibleTile, 1);
                TilePixels? pixels = renderer.Render(document, request);
                Assert.NotNull(pixels);
                Assert.InRange(pixels.Width, 1, 512);
                nonWhite += CountNonWhitePixels(pixels);
            }

            Assert.True(nonWhite > 50, $"rotated page appears blank (non-white={nonWhite})");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RendersBottomOfPageIntoSecondTileRow()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);
            using var renderer = new TileRenderer();
            // At scale 1 a 792pt page is 792px tall, so row 1 holds content near
            // the bottom. Row 0 already contains the text; this verifies offsets.
            var row0 = new TileRequest(new TileKey(0, 1024, 0, 0, 0), 0, 0, 1);
            var row1 = new TileRequest(new TileKey(0, 1024, 0, 0, 1), 0, 0, 1);

            TilePixels? top = renderer.Render(document, row0);
            TilePixels? bottom = renderer.Render(document, row1);

            Assert.NotNull(top);
            Assert.NotNull(bottom);
            Assert.True(CountNonWhitePixels(top) > CountNonWhitePixels(bottom));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static int CountNonWhitePixels(TilePixels pixels)
    {
        int count = 0;
        ReadOnlySpan<byte> data = pixels.Pixels;
        for (int i = 0; i + 3 < data.Length; i += 4)
        {
            if (data[i] < 200 || data[i + 1] < 200 || data[i + 2] < 200)
            {
                count++;
            }
        }

        return count;
    }
    [Fact]
    public void ReadsLinkAnnotations()
    {
        string path = PdfFixtureFactory.WriteLinkedTempFile();
        try
        {
            using PdfDocument document = PdfDocument.Open(path);

            IReadOnlyList<PdfLink> links = document.GetLinks(0);
            Assert.Equal(2, links.Count);

            PdfLink external = links.Single(l => l.IsExternal);
            Assert.Contains("example.com", external.Uri);
            Assert.Equal(696, (external.Top + external.Bottom) / 2, 1);
            Assert.Equal(72, external.Left, 1);
            Assert.False(external.IsInternal);

            PdfLink internalLink = links.Single(l => l.IsInternal);
            Assert.Equal(1, internalLink.DestinationPage);
            Assert.Equal(300, internalLink.DestinationYPoints, 1);
            Assert.Null(internalLink.Uri);

            Assert.Empty(document.GetLinks(1));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
