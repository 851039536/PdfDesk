using System.Text;
using PdfDesk.Pdf;
using PdfDesk.Rendering;

namespace PdfDesk.Bench;

/// <summary>
/// 生成「图片型 PDF」样例：先用 PDFium 把文字页渲染成位图，再把位图作为唯一的页面内容写回 PDF。
/// 用于验证 OCR / 扫描件搜索（页面没有文字层，只能靠识别）。
/// </summary>
internal static class ScanPdf
{
    public static byte[] Create()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"pdfdesk-scan-src-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(temp, SamplePdfProxy.Create());
        try
        {
            using PdfDocument document = PdfDocument.Open(temp);
            PdfPageInfo page = document.Pages[0];
            (int width, int height, _) = PdfDesk.Ocr.OcrGeometry.RenderSize(
                page.WidthPoints, page.HeightPoints, 200);

            using var renderer = new TileRenderer();
            TilePixels? pixels = renderer.RenderWholePage(document, 0, width, height);
            if (pixels is null)
            {
                throw new InvalidOperationException("渲染源页面失败。");
            }

            return ImageOnlyPdf.Create(pixels, page.WidthPoints, page.HeightPoints);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>把 BGRA 位图写成单页、无文字层的 PDF（图片 XObject + FlateDecode）。</summary>
    private static class ImageOnlyPdf
    {
        public static byte[] Create(TilePixels pixels, double pageWidthPoints, double pageHeightPoints)
        {
            byte[] rgb = ToRgb(pixels);

            string content = Encoding.ASCII.GetString(
                Encoding.ASCII.GetBytes($"q {pageWidthPoints:0.###} 0 0 {pageHeightPoints:0.###} 0 0 cm /Im0 Do Q\n"));

            string imageObject =
                $"<< /Type /XObject /Subtype /Image /Width {pixels.Width} /Height {pixels.Height} " +
                $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {rgb.Length} >>\nstream\n";

            string[] bodies =
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pageWidthPoints:0.###} {pageHeightPoints:0.###}] " +
                "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
                $"<< /Length {content.Length} >>\nstream\n{content}endstream",
                imageObject,
            ];

            using var stream = new MemoryStream();
            void WriteAscii(string text)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
            }

            WriteAscii("%PDF-1.4\n");
            var offsets = new List<long>(bodies.Length);

            for (int i = 0; i < bodies.Length; i++)
            {
                offsets.Add(stream.Position);
                WriteAscii($"{i + 1} 0 obj\n{bodies[i]}");
                if (i == 4)
                {
                    // 图片数据是二进制，不能用 ASCII 编码往返；注意 stream 数据后不能多插换行
                    stream.Write(rgb, 0, rgb.Length);
                    WriteAscii("\nendstream");
                }

                WriteAscii("\nendobj\n");
            }

            long xref = stream.Position;
            WriteAscii($"xref\n0 {bodies.Length + 1}\n");
            WriteAscii("0000000000 65535 f \n");
            foreach (long offset in offsets)
            {
                WriteAscii($"{offset:D10} 00000 n \n");
            }

            WriteAscii($"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return stream.ToArray();
        }

        private static byte[] ToRgb(TilePixels pixels)
        {
            var rgb = new byte[pixels.Width * pixels.Height * 3];
            byte[] buffer = pixels.Buffer;
            int source = 0;
            int target = 0;
            for (int i = 0; i < pixels.Width * pixels.Height; i++)
            {
                rgb[target] = buffer[source + 2];     // R (BGRA -> RGB)
                rgb[target + 1] = buffer[source + 1]; // G
                rgb[target + 2] = buffer[source];     // B
                source += 4;
                target += 3;
            }

            return rgb;
        }
    }
}

/// <summary>Bench 的 SamplePdf 是 private，这里用同样的内容生成一份（只用于扫描样例）。</summary>
internal static class SamplePdfProxy
{
    public static byte[] Create()
    {
        const string content1 =
            "BT /F1 24 Tf 72 700 Td (Hello PdfDesk 2026) Tj ET\n" +
            "BT /F1 18 Tf 72 650 Td (Second line for search) Tj ET\n" +
            "BT /F1 18 Tf 72 600 Td (Another search hit) Tj ET";
        const string page =
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
            "/Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>";

        string[] bodies =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            page,
            $"<< /Length {Encoding.ASCII.GetByteCount(content1)} >>\nstream\n{content1}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];

        using var stream = new MemoryStream();
        void Write(string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        Write("%PDF-1.4\n");
        var offsets = new List<long>(bodies.Length);
        for (int i = 0; i < bodies.Length; i++)
        {
            offsets.Add(stream.Position);
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        long xref = stream.Position;
        Write($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return stream.ToArray();
    }
}
