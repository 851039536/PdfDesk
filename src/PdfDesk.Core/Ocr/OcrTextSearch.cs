namespace PdfDesk.Ocr;

/// <summary>OCR 文本里的一处命中（行级定位，用于搜索列表与画布高亮）。</summary>
public readonly record struct OcrMatch(int LineIndex, int Start, int Count, string Snippet);

/// <summary>
/// 在识别结果上做大小写/全词匹配。按行匹配而不是整页 IndexOf：
/// 命中需要能定位到具体行框，跨行关键字（扫描件的断行）本来也不该算一处命中。
/// </summary>
public static class OcrTextSearch
{
    public static IReadOnlyList<OcrMatch> Find(
        OcrPageText page, string query, bool matchCase = false, bool wholeWord = false, int limit = 200)
    {
        var matches = new List<OcrMatch>();
        if (string.IsNullOrEmpty(query) || page.Lines.Count == 0 || limit <= 0)
        {
            return matches;
        }

        StringComparison comparison = matchCase
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        for (int lineIndex = 0; lineIndex < page.Lines.Count; lineIndex++)
        {
            string text = page.Lines[lineIndex].Text ?? "";
            int from = 0;
            while (from <= text.Length - query.Length)
            {
                int index = text.IndexOf(query, from, comparison);
                if (index < 0)
                {
                    break;
                }

                bool boundaryOk = !wholeWord
                    || (IsBoundary(text, index - 1) && IsBoundary(text, index + query.Length));
                if (boundaryOk)
                {
                    matches.Add(new OcrMatch(lineIndex, index, query.Length, Snippet(text, index, query.Length)));
                    if (matches.Count >= limit)
                    {
                        return matches;
                    }
                }

                from = index + Math.Max(1, query.Length);
            }
        }

        return matches;
    }

    private static bool IsBoundary(string text, int index)
    {
        if (index < 0 || index >= text.Length)
        {
            return true;
        }

        char c = text[index];
        return !char.IsLetterOrDigit(c) && c != '_';
    }

    private static string Snippet(string text, int index, int count)
    {
        int start = Math.Max(0, index - 12);
        int end = Math.Min(text.Length, index + count + 12);
        string snippet = text[start..end].Trim();
        return start > 0 ? "…" + snippet : snippet;
    }
}
