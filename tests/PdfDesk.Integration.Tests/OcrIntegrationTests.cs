using PdfDesk.Ml;
using PdfDesk.Ml.Ocr;
using PdfDesk.Ocr;
using PdfDesk.Pdf;
using PdfDesk.Rendering;
using Xunit;

namespace PdfDesk.Integration.Tests;

/// <summary>
/// 真实引擎的端到端识别：生成文字 PDF → 按 200 DPI 渲染 → OCR → 断言文本。
/// 首次运行会加载 Tiny 模型（约 6 MB，数百毫秒），不联网。
/// </summary>
public sealed class OcrIntegrationTests
{
    [Fact]
    public void RecognizesRenderedTextPage()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            using var document = PdfDocument.Open(path);
            using var renderer = new TileRenderer();
            PdfPageInfo page = document.Pages[0];
            (int width, int height, _) = OcrGeometry.RenderSize(page.WidthPoints, page.HeightPoints, 200);

            TilePixels? pixels = renderer.RenderWholePage(document, 0, width, height);
            Assert.NotNull(pixels);

            var result = OcrEngine.Shared.Recognize(pixels!, CancellationToken.None);
            Assert.NotEmpty(result.Lines);

            string text = string.Join(" ", result.Lines.Select(l => l.Text));
            Assert.Contains("PdfDesk", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("2026", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void GeometryMapsImageBoxesBackFromRotatedPages()
    {
        // /Rotate 90 的页面：显示尺寸 792x612，用户空间 612x792。
        // 显示点 (dx,dy) 对应用户空间 (dy,dx)。
        OcrUserBox box = OcrGeometry.ImageBoxToUserSpace(100, 200, 300, 260, 1.0, 612, 792, rotationQuarter: 1);

        Assert.Equal(200, box.Left, 3);
        Assert.Equal(100, box.Bottom, 3);
        Assert.Equal(260, box.Right, 3);
        Assert.Equal(300, box.Top, 3);
    }

    [Fact]
    public void MediumPackInstallsFromExportedZipWhenPresent()
    {
        string? repo = FindRepoRoot();
        string zip = repo is null
            ? ""
            : Path.Combine(repo, "dist", "PdfDesk-ocr-medium-v1.zip");
        if (!File.Exists(zip))
        {
            return; // 可选产物：没有导出过 Medium 包时跳过
        }

        string previous = OcrMediaPaths.Root;
        string root = Path.Combine(Path.GetTempPath(), "pdfdesk-medium-" + Guid.NewGuid().ToString("N"));
        try
        {
            OcrMediaPaths.Root = root;
            OcrModelPack.InstallFromZip(zip);

            Assert.True(OcrModelPack.IsInstalled);
            foreach (MediumPackFile file in MediumPackManifest.Files)
            {
                Assert.True(File.Exists(Path.Combine(OcrModelPack.Directory, file.Name)));
            }
        }
        finally
        {
            OcrMediaPaths.Root = previous;
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch
            {
                // 临时目录清理失败不影响结论
            }
        }
    }

    private static string? FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PdfDesk.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
