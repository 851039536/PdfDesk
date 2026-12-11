using System.Text;

namespace PdfDesk.Ocr;

/// <summary>
/// 一页的识别结果（按阅读顺序）。只保留文本与行框，不保留位图；
/// <see cref="Text"/> 是行文本按换行拼接的结果，供搜索、复制与翻译使用。
/// </summary>
public sealed class OcrPageText
{
    private readonly OcrLine[] _lines;

    public OcrPageText(int pageIndex, IReadOnlyList<OcrLine> lines)
    {
        PageIndex = pageIndex;
        _lines = [.. lines];
        Text = BuildText(_lines);
    }

    public int PageIndex { get; }

    public IReadOnlyList<OcrLine> Lines => _lines;

    public string Text { get; }

    public bool IsEmpty => _lines.Length == 0 || Text.Length == 0;

    /// <summary>按段落分组（行距较大的空隙视为新段落），供双语对照左栏使用。</summary>
    public IReadOnlyList<IReadOnlyList<OcrLine>> Paragraphs => OcrReadingOrder.BuildParagraphs(_lines);

    private static string BuildText(IReadOnlyList<OcrLine> lines)
    {
        if (lines.Count == 0)
        {
            return "";
        }

        var builder = new StringBuilder();
        foreach (IReadOnlyList<OcrLine> paragraph in OcrReadingOrder.BuildParagraphs(lines))
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            foreach (OcrLine line in paragraph)
            {
                if (!string.IsNullOrWhiteSpace(line.Text))
                {
                    builder.AppendLine(line.Text.TrimEnd());
                }
            }
        }

        return builder.ToString().TrimEnd();
    }
}
