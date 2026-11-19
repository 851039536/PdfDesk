using System.Text;
using PdfDesk.Pdf;

namespace PdfDesk.Selection;

public static class SelectionTextBuilder
{
    public static string Build(
        IReadOnlyList<SelectionSpan> spans,
        Func<int, PdfTextPage?> pageProvider)
    {
        var text = new StringBuilder();
        foreach (SelectionSpan span in spans)
        {
            if (span.Count <= 0)
            {
                continue;
            }

            PdfTextPage? page = pageProvider(span.PageIndex);
            if (page is null)
            {
                continue;
            }

            string pageText = page.GetText(span.Start, span.Count).TrimEnd('\r', '\n');
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(pageText);
        }

        return text.ToString();
    }
}
