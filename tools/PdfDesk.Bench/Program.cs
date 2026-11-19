using System.Diagnostics;
using PdfDesk.Pdf;
using PdfDesk.Rendering;

namespace PdfDesk.Bench;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("usage: PdfDesk.Bench <file.pdf> | --make-sample <out.pdf>");
            return 1;
        }

        if (args[0] == "--make-sample" && args.Length >= 2)
        {
            File.WriteAllBytes(args[1], SamplePdf.Create());
            Console.WriteLine($"sample written: {args[1]}");
            return 0;
        }

        if (args[0] == "--make-large" && args.Length >= 3 && int.TryParse(args[2], out int pageCount))
        {
            File.WriteAllBytes(args[1], LargePdf.Create(Math.Clamp(pageCount, 1, 20000)));
            Console.WriteLine($"large sample written: {args[1]} ({new FileInfo(args[1]).Length / 1024} KB, {pageCount} pages)");
            return 0;
        }

        if (args[0] == "--make-cjk" && args.Length >= 2)
        {
            File.WriteAllBytes(args[1], CjkPdf.Create());
            Console.WriteLine($"cjk sample written: {args[1]}");
            return 0;
        }

        if (args[0] == "--password-check" && args.Length >= 3)
        {
            string encryptedFile = args[1];
            string password = args[2];

            try
            {
                using PdfDocument unexpected = PdfDocument.Open(encryptedFile);
                Console.WriteLine("no password: UNEXPECTED SUCCESS");
            }
            catch (PdfiumException ex)
            {
                Console.WriteLine($"no password: {ex.Error} (password error={ex.IsPasswordError})");
            }

            try
            {
                using PdfDocument unexpected = PdfDocument.Open(encryptedFile, "wrong");
                Console.WriteLine("wrong password: UNEXPECTED SUCCESS");
            }
            catch (PdfiumException ex)
            {
                Console.WriteLine($"wrong password: {ex.Error} (password error={ex.IsPasswordError})");
            }

            using PdfDocument passwordDoc = PdfDocument.Open(encryptedFile, password);
            using PdfTextPage passwordText = passwordDoc.CreateTextPage(0);
            using var passwordRenderer = new TileRenderer();
            var passwordRequest = new TileRequest(new TileKey(0, 4, 0, 0, 0), 0, 0, 1);
            TilePixels? passwordPixels = passwordRenderer.Render(passwordDoc, passwordRequest);
            Console.WriteLine($"correct password: pages={passwordDoc.PageCount}, " +
                              $"text='{passwordText.GetText()[..Math.Min(40, passwordText.CharCount)]}', " +
                              $"non-white={CountNonWhite(passwordPixels)}");
            return 0;
        }

        if ((args[0] == "--thread-after-init" || args[0] == "--thread-init" || args[0] == "--thread-applike") && args.Length >= 2)
        {
            string probePath = args[1];
            bool workerFirst = args[0] == "--thread-init";
            bool appLike = args[0] == "--thread-applike";
            int workerNonWhite = 0;
            PdfDocument? mainDoc = null;

            if (!workerFirst)
            {
                mainDoc = PdfDocument.Open(probePath);
            }

            var thread = new Thread(() =>
            {
                using PdfDocument probeDoc = PdfDocument.Open(probePath);
                using var probeRenderer = new TileRenderer();
                var request = new TileRequest(new TileKey(0, appLike ? 5 : 4, probeDoc.Pages[0].Rotation, 0, 0), 0, 0, 1);
                TilePixels? pixels = probeRenderer.Render(probeDoc, request);
                workerNonWhite = CountNonWhite(pixels);
            });
            thread.Start();
            thread.Join();
            mainDoc?.Dispose();
            Console.WriteLine($"worker non-white: {workerNonWhite}");

            if (workerFirst)
            {
                using PdfDocument doc = PdfDocument.Open(probePath);
                using var mainProbeRenderer = new TileRenderer();
                var mainProbeRequest = new TileRequest(new TileKey(0, 4, doc.Pages[0].Rotation, 0, 0), 0, 0, 1);
                Console.WriteLine($"main non-white after worker init: {CountNonWhite(mainProbeRenderer.Render(doc, mainProbeRequest))}");
            }

            return 0;
        }

        string path = args[0];
        if (!File.Exists(path))
        {
            Console.WriteLine($"not found: {path}");
            return 1;
        }

        var openWatch = Stopwatch.StartNew();
        using PdfDocument document = PdfDocument.Open(path);
        openWatch.Stop();
        Console.WriteLine($"open: {openWatch.ElapsedMilliseconds} ms, pages: {document.PageCount}");

        using var renderer = new TileRenderer();
        var renderWatch = Stopwatch.StartNew();
        int rendered = 0;
        long bytes = 0;
        TilePixels? firstTile = null;
        for (int page = 0; page < document.PageCount && page < 20; page++)
        {
            int rotation = document.Pages[page].Rotation;
            var request = new TileRequest(new TileKey(page, 4, rotation, 0, 0), 0, 0, 1);
            TilePixels? pixels = renderer.Render(document, request);
            if (pixels is not null)
            {
                rendered++;
                bytes += pixels.ByteCount;
                firstTile ??= pixels;
            }
        }

        renderWatch.Stop();

        // Simulated fast scroll across 50 pages with a 128 MB cache budget.
        var cache = new TileCache(128L * 1024 * 1024);
        var scrollWatch = Stopwatch.StartNew();
        int scrollTiles = 0;
        for (int page = 0; page < Math.Min(50, document.PageCount); page++)
        {
            for (int row = 0; row < 2; row++)
            {
                var request = new TileRequest(new TileKey(page, 4, document.Pages[page].Rotation, 0, row), 0, 0, 1);
                TilePixels? pixels = renderer.Render(document, request);
                if (pixels is not null)
                {
                    cache.Add(request.Key, pixels);
                    scrollTiles++;
                }
            }
        }

        scrollWatch.Stop();
        using Process process = Process.GetCurrentProcess();
        Console.WriteLine($"open: {openWatch.ElapsedMilliseconds} ms ({openWatch.ElapsedMilliseconds / Math.Max(1, document.PageCount):0.00} ms/page), pages: {document.PageCount}");
        Console.WriteLine($"rendered: {rendered} pages in {renderWatch.ElapsedMilliseconds} ms " +
                          $"({renderWatch.ElapsedMilliseconds / Math.Max(1, rendered)} ms/page), " +
                          $"tile bytes: {bytes / 1024 / 1024} MB");
        Console.WriteLine($"scroll sim: {scrollTiles} tiles in {scrollWatch.ElapsedMilliseconds} ms, " +
                          $"cache: {cache.Bytes / 1024 / 1024} MB / {cache.BudgetBytes / 1024 / 1024} MB");
        Console.WriteLine($"private bytes: {process.PrivateMemorySize64 / 1024 / 1024} MB");

        int nonWhite = 0;
        if (firstTile is not null)
        {
            ReadOnlySpan<byte> data = firstTile.Pixels;
            for (int i = 0; i + 3 < data.Length; i += 4)
            {
                if (data[i] < 200 || data[i + 1] < 200 || data[i + 2] < 200)
                {
                    nonWhite++;
                }
            }
        }

        Console.WriteLine($"first tile non-white pixels: {nonWhite}");

        foreach (int bucket in new[] { 1024, 1280 })
        {
            var probe = new TileRequest(new TileKey(0, bucket, document.Pages[0].Rotation, 0, 0), 0, 0, 1);
            TilePixels? probePixels = renderer.Render(document, probe);
            int probeNonWhite = 0;
            if (probePixels is not null)
            {
                ReadOnlySpan<byte> data = probePixels.Pixels;
                for (int i = 0; i + 3 < data.Length; i += 4)
                {
                    if (data[i] < 200 || data[i + 1] < 200 || data[i + 2] < 200)
                    {
                        probeNonWhite++;
                    }
                }
            }

            Console.WriteLine($"bucket {bucket}: {probePixels?.Width}x{probePixels?.Height} non-white={probeNonWhite}");
        }

        try
        {
            using PdfTextPage textPage = document.CreateTextPage(0);
            string extracted = textPage.GetText().Replace('\r', ' ').Replace('\n', ' ');
            Console.WriteLine($"text chars: {textPage.CharCount}, text: {extracted[..Math.Min(120, extracted.Length)]}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"text extraction failed: {ex.Message}");
        }

        return 0;
    }

    private static class LargePdf
    {
        public static byte[] Create(int pageCount)
        {
            int fontObject = 3 + 2 * pageCount;
            var kids = new System.Text.StringBuilder();
            for (int i = 0; i < pageCount; i++)
            {
                if (i > 0)
                {
                    kids.Append(' ');
                }

                kids.Append(3 + 2 * i).Append(" 0 R");
            }

            var bodies = new System.Collections.Generic.List<string>(2 + pageCount * 2 + 1)
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                $"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>",
            };

            for (int i = 0; i < pageCount; i++)
            {
                string content = $"BT /F1 18 Tf 72 720 Td (Page {i + 1} of {pageCount}) Tj ET";
                bodies.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                           $"/Resources << /Font << /F1 {fontObject} 0 R >> >> /Contents {4 + 2 * i} 0 R >>");
                bodies.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
            }

            bodies.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            return Build(bodies);
        }
    }

    private static int CountNonWhite(TilePixels? pixels)
    {
        if (pixels is null)
        {
            return -1;
        }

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

    private static class CjkPdf
    {
        public static byte[] Create()
        {
            // "你好 PdfDesk" and "中文阅读器" as UTF-16BE code units for UniGB-UCS2-H.
            const string content =
                "BT /F1 28 Tf 72 700 Td <4F60597D0020005000640066004400650073006B0020> Tj ET\n" +
                "BT /F1 28 Tf 72 640 Td <4E2D658796058BFB5668> Tj ET";

            string[] bodies =
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
                $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
                "<< /Type /Font /Subtype /Type0 /BaseFont /SimSun /Encoding /UniGB-UCS2-H /DescendantFonts [6 0 R] >>",
                "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /SimSun /CIDSystemInfo << /Registry (Adobe) /Ordering (GB1) /Supplement 2 >> /FontDescriptor 7 0 R /DW 1000 >>",
                "<< /Type /FontDescriptor /FontName /SimSun /Flags 6 /FontBBox [-10 -200 1000 900] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 80 >>",
            ];
            return Build(bodies);
        }
    }

    private static byte[] Build(System.Collections.Generic.IReadOnlyList<string> bodies)
    {
        using var stream = new MemoryStream();
        void Write(string text)
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        Write("%PDF-1.4\n");
        var offsets = new List<long>(bodies.Count);
        for (int i = 0; i < bodies.Count; i++)
        {
            offsets.Add(stream.Position);
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        long xref = stream.Position;
        Write($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {bodies.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return stream.ToArray();
    }

    private static class SamplePdf
    {
        public static byte[] Create()
        {
            const string content1 = "BT /F1 24 Tf 72 700 Td (Hello PdfDesk 2026) Tj ET\n" +
                                    "BT /F1 18 Tf 72 650 Td (Second line for search) Tj ET\n" +
                                    "BT /F1 18 Tf 72 600 Td (Another search hit) Tj ET";
            const string content2 = "BT /F1 24 Tf 72 700 Td (Rotated page content) Tj ET";
            string[] bodies =
            [
                "<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R >>",
                "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 7 0 R >> >> /Contents 4 0 R >>",
                $"<< /Length {content1.Length} >>\nstream\n{content1}\nendstream",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate 90 /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>",
                $"<< /Length {content2.Length} >>\nstream\n{content2}\nendstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /Outlines /First 9 0 R /Last 9 0 R /Count 1 >>",
                "<< /Title (Chapter One) /Parent 8 0 R /Dest [3 0 R /Fit] >>",
            ];
            return Build(bodies);
        }
    }
}
