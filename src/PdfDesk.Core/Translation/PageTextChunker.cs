using System.Text;

namespace PdfDesk.Translation;

/// <summary>
/// 把一页/一段长文本切成不超过 <see cref="TranslateClient.MaxInputChars"/> 的块（双语与整页翻译用）。
///
/// 为什么按行切而不是直接截断: 整页翻译的译文需要保留原始换行结构，
/// 在行边界切开后逐块翻译再按换行拼回，读者看到的段落顺序不会乱。
/// 只有单行本身超长时才硬切，并且不会把代理对切成半个字符。
/// </summary>
public static class PageTextChunker
{
    /// <summary>默认最多翻译多少块（控制单页费用；超出部分明确标注为截断）</summary>
    public const int DefaultMaxChunks = 4;

    public static IReadOnlyList<string> Chunk(
        string text, out bool truncated, int maxChars = TranslateClient.MaxInputChars, int maxChunks = DefaultMaxChunks)
    {
        truncated = false;
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return chunks;
        }

        if (maxChars <= 0 || maxChunks <= 0)
        {
            return chunks;
        }

        var current = new StringBuilder();
        foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.TrimEnd();
            if (line.Length == 0 && current.Length == 0)
            {
                continue;
            }

            // 单行超长: 先冲刷已有内容，再按长度硬切
            if (line.Length > maxChars)
            {
                Flush(chunks, current);
                foreach (string piece in SplitLongLine(line, maxChars))
                {
                    if (chunks.Count >= maxChunks)
                    {
                        truncated = true;
                        return chunks;
                    }

                    chunks.Add(piece);
                }

                continue;
            }

            int added = line.Length + (current.Length > 0 ? 1 : 0);
            if (current.Length > 0 && current.Length + added > maxChars)
            {
                Flush(chunks, current);
                if (chunks.Count >= maxChunks)
                {
                    truncated = true;
                    return chunks;
                }
            }

            if (current.Length > 0)
            {
                current.Append('\n');
            }

            current.Append(line);
        }

        Flush(chunks, current);

        if (chunks.Count > maxChunks)
        {
            truncated = true;
            chunks.RemoveRange(maxChunks, chunks.Count - maxChunks);
        }

        return chunks;
    }

    private static void Flush(List<string> chunks, StringBuilder current)
    {
        string piece = current.ToString().Trim();
        current.Clear();
        if (piece.Length > 0)
        {
            chunks.Add(piece);
        }
    }

    /// <summary>按长度硬切一行；优先在空格处断开，且不切代理对</summary>
    private static IEnumerable<string> SplitLongLine(string line, int maxChars)
    {
        int start = 0;
        while (start < line.Length)
        {
            int length = Math.Min(maxChars, line.Length - start);
            if (start + length < line.Length)
            {
                int space = line.LastIndexOf(' ', start + length - 1, length);
                if (space > start)
                {
                    length = space - start + 1;
                }
            }

            int end = start + length;
            if (end < line.Length && end > start && char.IsHighSurrogate(line[end - 1]))
            {
                end--;
            }

            string piece = line[start..end].Trim();
            if (piece.Length > 0)
            {
                yield return piece;
            }

            start = end;
        }
    }
}
