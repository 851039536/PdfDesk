namespace PdfDesk.Selection;

public readonly record struct SelectionSpan(int PageIndex, int Start, int Count);

/// <summary>Normalizes a drag between two page positions into per-page character spans.</summary>
public static class SelectionRange
{
    /// <summary>一次拖选最多累及多少页，防止在超大文档里全选手滑时创建过多高亮矩形。</summary>
    public const int MaxPages = 100;

    public static IReadOnlyList<SelectionSpan> Build(
        int anchorPage,
        int anchorIndex,
        int targetPage,
        int targetIndex,
        Func<int, int> charCountOfPage,
        int maxPages = MaxPages)
    {
        var spans = new List<SelectionSpan>();
        if (anchorPage < 0 || targetPage < 0)
        {
            return spans;
        }

        if (targetPage < anchorPage || (targetPage == anchorPage && targetIndex < anchorIndex))
        {
            (anchorPage, targetPage) = (targetPage, anchorPage);
            (anchorIndex, targetIndex) = (targetIndex, anchorIndex);
        }

        if (targetPage - anchorPage + 1 > maxPages)
        {
            anchorPage = targetPage - maxPages + 1;
            anchorIndex = 0;
        }

        int anchorCount = charCountOfPage(anchorPage);
        int targetCount = charCountOfPage(targetPage);

        if (anchorPage == targetPage)
        {
            int start = Math.Max(0, Math.Min(anchorIndex, targetIndex));
            int end = Math.Min(anchorCount - 1, Math.Max(anchorIndex, targetIndex));
            if (end >= start)
            {
                spans.Add(new SelectionSpan(anchorPage, start, end - start + 1));
            }

            return spans;
        }

        anchorIndex = Math.Clamp(anchorIndex, 0, Math.Max(0, anchorCount - 1));
        targetIndex = Math.Clamp(targetIndex, 0, Math.Max(0, targetCount - 1));

        if (anchorCount - anchorIndex > 0)
        {
            spans.Add(new SelectionSpan(anchorPage, anchorIndex, anchorCount - anchorIndex));
        }

        for (int page = anchorPage + 1; page < targetPage; page++)
        {
            int count = charCountOfPage(page);
            if (count > 0)
            {
                spans.Add(new SelectionSpan(page, 0, count));
            }
        }

        if (targetIndex >= 0)
        {
            spans.Add(new SelectionSpan(targetPage, 0, targetIndex + 1));
        }

        return spans;
    }

    /// <summary>
    /// Expands a character index to the word around it (double-click selection).
    /// Letters, digits and underscore are word characters; CJK ideographs count as
    /// letters, so a run of Chinese selects as one word — same as most readers.
    /// </summary>
    public static (int Start, int Count) ExpandToWord(Func<int, char> charAt, int charCount, int index)
    {
        if (charCount <= 0 || index < 0 || index >= charCount)
        {
            return (0, 0);
        }

        if (!IsWordChar(charAt(index)))
        {
            // Punctuation or whitespace: select just that character instead of guessing.
            return (index, 1);
        }

        int start = index;
        while (start > 0 && IsWordChar(charAt(start - 1)))
        {
            start--;
        }

        int end = index;
        while (end + 1 < charCount && IsWordChar(charAt(end + 1)))
        {
            end++;
        }

        return (start, end - start + 1);
    }

    public static bool IsWordChar(char value)
    {
        return char.IsLetterOrDigit(value) || value == '_';
    }
}
