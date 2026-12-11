using System.Text;

namespace PdfDesk.Ocr;

/// <summary>
/// 识别结果的阅读顺序与段落重建（纯函数，可离线单测）。
///
/// 先按纵向带把检测框聚成行（同一行的升降部会略微重叠），行内按左→右排序，
/// 行与行之间按行距合并成段落。中英文混排的空格规则与 SnipasteOCR 一致：
/// CJK 之间不补空格，中英/数字之间补一个，连字符/括号/闭标点两侧不补。
/// </summary>
public static class OcrReadingOrder
{
    /// <summary>两行竖直重叠达到较矮一行的一半，就算同一行。</summary>
    private const double RowOverlapRatio = 0.5;

    /// <summary>行距超过平均行高的这个倍数，视为新段落。</summary>
    private const double ParagraphGapRatio = 0.9;

    /// <summary>按阅读顺序（先上→下分行，再左→右）排序。</summary>
    public static IReadOnlyList<OcrLine> Sort(IReadOnlyList<OcrLine> lines)
    {
        var result = new List<OcrLine>(lines.Count);
        foreach (IReadOnlyList<OcrLine> row in BuildRows(lines))
        {
            result.AddRange(row);
        }

        return result;
    }

    /// <summary>把识别行按段落分组；每组内部已经是阅读顺序。</summary>
    public static IReadOnlyList<IReadOnlyList<OcrLine>> BuildParagraphs(IReadOnlyList<OcrLine> lines)
    {
        var rows = BuildRows(lines).ToList();
        var paragraphs = new List<IReadOnlyList<OcrLine>>();
        if (rows.Count == 0)
        {
            return paragraphs;
        }

        double averageHeight = rows.SelectMany(r => r).Average(l => Math.Max(1, l.Height));
        double gapThreshold = Math.Max(4, averageHeight * ParagraphGapRatio);

        var current = new List<OcrLine>(rows[0]);
        for (int i = 1; i < rows.Count; i++)
        {
            OcrLine previous = rows[i - 1][^1];
            OcrLine next = rows[i][0];
            double gap = previous.Bottom - next.Top;

            if (gap > gapThreshold)
            {
                paragraphs.Add(current);
                current = [];
            }

            current.AddRange(rows[i]);
        }

        if (current.Count > 0)
        {
            paragraphs.Add(current);
        }

        return paragraphs;
    }

    /// <summary>把一段已排序的行拼成文本（行间换行）。</summary>
    public static string ToText(IReadOnlyList<OcrLine> lines)
    {
        var builder = new StringBuilder();
        foreach (IReadOnlyList<OcrLine> paragraph in BuildParagraphs(lines))
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            foreach (IReadOnlyList<OcrLine> row in BuildRows(paragraph))
            {
                string text = RowText(row);
                if (text.Length > 0)
                {
                    builder.AppendLine(text);
                }
            }
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>一行内多个文本块按左→右拼接，按中英文规则补空格。</summary>
    public static string RowText(IReadOnlyList<OcrLine> row)
    {
        var builder = new StringBuilder();
        foreach (OcrLine line in row.OrderBy(l => l.Left))
        {
            string text = line.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0 && NeedsSpace(builder[^1], text[0]))
            {
                builder.Append(' ');
            }

            builder.Append(text);
        }

        return builder.ToString();
    }

    private static List<List<OcrLine>> BuildRows(IReadOnlyList<OcrLine> lines)
    {
        var rows = new List<(double Top, double Bottom, List<OcrLine> Lines)>();
        foreach (OcrLine line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text) || line.Height <= 0)
            {
                continue;
            }

            int match = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                double overlap = Math.Min(rows[i].Top, line.Top) - Math.Max(rows[i].Bottom, line.Bottom);
                double minHeight = Math.Min(rows[i].Top - rows[i].Bottom, line.Height);
                if (minHeight > 0 && overlap >= minHeight * RowOverlapRatio)
                {
                    match = i;
                    break;
                }
            }

            if (match < 0)
            {
                rows.Add((line.Top, line.Bottom, [line]));
            }
            else
            {
                var row = rows[match];
                row.Top = Math.Max(row.Top, line.Top);
                row.Bottom = Math.Min(row.Bottom, line.Bottom);
                row.Lines.Add(line);
                rows[match] = row;
            }
        }

        return rows
            .OrderByDescending(r => r.Top)
            .Select(r => r.Lines.OrderBy(l => l.Left).ToList())
            .ToList();
    }

    /// <summary>
    /// 相邻两字符之间是否需要补空格。
    /// 规则: 两侧都是 CJK 时不补（中文没有词间空格）；开括号/连字符/闭标点两侧不补；
    /// 其余情况补一个，避免中英混排被粘成「OCR识别」。
    /// </summary>
    public static bool NeedsSpace(char left, char right)
    {
        if (char.IsWhiteSpace(left) || char.IsWhiteSpace(right))
        {
            return false;
        }

        if (IsCjk(left) && IsCjk(right))
        {
            return false;
        }

        if (IsNoSpaceBefore(right) || IsNoSpaceAfter(left))
        {
            return false;
        }

        return true;
    }

    private static bool IsCjk(char c) =>
        (c >= 0x4E00 && c <= 0x9FFF) ||
        (c >= 0x3400 && c <= 0x4DBF) ||
        (c >= 0x3000 && c <= 0x303F) ||
        (c >= 0xFF00 && c <= 0xFFEF) ||
        (c >= 0x3040 && c <= 0x30FF);

    private static bool IsTightPunctuation(char c) => c is '-' or '/' or '\\' or '\u2013' or '\u2014';

    private static bool IsNoSpaceBefore(char c) =>
        IsTightPunctuation(c) ||
        c is '。' or '，' or '、' or '；' or '：' or '？' or '！' or '）' or '》' or '」'
            or '.' or ',' or ';' or ':' or '?' or '!' or ')' or ']' or '}' or '%';

    private static bool IsNoSpaceAfter(char c) =>
        IsTightPunctuation(c) ||
        c is '(' or '[' or '{' or '（' or '【' or '《' or '「' or '『'
            or '。' or '，' or '、' or '；' or '：' or '？' or '！' or '）' or '》' or '」'
            or '.' or ',' or ';' or ':' or '?' or '!' or ')' or ']' or '}' or '%';
}
