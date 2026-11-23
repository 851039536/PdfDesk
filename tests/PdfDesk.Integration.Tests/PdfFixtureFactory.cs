using System.Text;

namespace PdfDesk.Integration.Tests;

internal static class PdfFixtureFactory
{
    public const string FirstLine = "Hello PdfDesk 2026";
    public const string SecondLine = "Second line for search";

    public static string WriteTempFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pdfdesk-test-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, CreateTwoPagePdf());
        return path;
    }

    public static byte[] CreateTwoPagePdf()
    {
        string content1 =
            $"BT /F1 24 Tf 72 700 Td ({FirstLine}) Tj ET\n" +
            $"BT /F1 18 Tf 72 650 Td ({SecondLine}) Tj ET";
        string content2 = "BT /F1 24 Tf 72 700 Td (Rotated page content) Tj ET";

        string[] bodies =
        [
            "<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 7 0 R >> >> /Contents 4 0 R >>",
            StreamObject(content1),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate 90 /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>",
            StreamObject(content2),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Outlines /First 9 0 R /Last 9 0 R /Count 1 >>",
            "<< /Title (Chapter One) /Parent 8 0 R /Dest [3 0 R /Fit] >>",
        ];

        return Build(bodies);
    }

    /// <summary>Two pages, page 1 carries a URI link and an internal /XYZ link.</summary>
    public static string WriteLinkedTempFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pdfdesk-links-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, CreateLinkedPdf());
        return path;
    }

    public static byte[] CreateLinkedPdf()
    {
        string content1 = "BT /F1 24 Tf 72 700 Td (Link page) Tj ET";
        string content2 = "BT /F1 24 Tf 72 700 Td (Target page) Tj ET";

        string[] bodies =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 7 0 R >> >> /Contents 4 0 R /Annots [8 0 R 9 0 R] >>",
            StreamObject(content1),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>",
            StreamObject(content2),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Annot /Subtype /Link /Rect [72 680 300 712] /Border [0 0 0] /A << /S /URI /URI (https://example.com/pdfdesk) >> >>",
            "<< /Type /Annot /Subtype /Link /Rect [72 620 300 652] /Border [0 0 0] /Dest [5 0 R /XYZ 0 300 0] >>",
        ];

        return Build(bodies);
    }

    private static string StreamObject(string content)
    {
        return $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream";
    }

    private static byte[] Build(string[] bodies)
    {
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
        Write($"xref\n0 {bodies.Length + 1}\n");
        Write("0000000000 65535 f \n");
        foreach (long offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return stream.ToArray();
    }
}
