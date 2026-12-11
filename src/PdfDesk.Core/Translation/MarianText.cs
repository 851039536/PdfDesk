using System.Text;

namespace PdfDesk.Translation;

/// <summary>
/// 把一段文本切成适合 NMT 的句子（纯函数，供离线单测）。
///
/// 为什么必须切: OPUS-MT 的训练与位置编码上限都在 512 token 级别, 整页文字一次喂进去
/// 后段会被截断; 而且长句的译文质量明显差于逐句翻译。
/// 规则刻意保守: 只在明确的句末标点后切, 不切小数点/英文缩写里的点,
/// 单句超过 maxChars 时退化为按空格/长度硬切。
/// </summary>
public static class MarianText
{
    public const int DefaultMaxChars = 240;

    public static IReadOnlyList<string> SplitSentences(string text, int maxChars = DefaultMaxChars)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var current = new StringBuilder();
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                current.Append(c);

                if (!IsSentenceEnd(c))
                {
                    continue;
                }

                if (c == '.' && !IsDotSentenceEnd(line, i))
                {
                    continue;
                }

                // 句末标点后面紧跟的收尾引号/括号属于同一句
                while (i + 1 < line.Length && IsClosing(line[i + 1]))
                {
                    current.Append(line[++i]);
                }

                Flush(result, current, maxChars);
            }

            Flush(result, current, maxChars);
        }

        return result;
    }

    private static bool IsSentenceEnd(char c)
        => c is '。' or '！' or '？' or '；' or '…' or '!' or '?' or ';' or '.';

    private static bool IsClosing(char c)
        => c is '"' or '\'' or '”' or '’' or '」' or '』' or ')' or '）' or '】';

    /// <summary>英文句点: 后面必须是空白/结束, 且紧邻的不是数字 (避开 3.14 与 v1.2)</summary>
    private static bool IsDotSentenceEnd(string line, int index)
    {
        if (index + 1 < line.Length && !char.IsWhiteSpace(line[index + 1]))
        {
            return false;
        }

        if (index > 0 && char.IsDigit(line[index - 1]))
        {
            return false;
        }

        return true;
    }

    private static void Flush(List<string> result, StringBuilder current, int maxChars)
    {
        string piece = current.ToString().Trim();
        current.Clear();
        if (piece.Length == 0)
        {
            return;
        }

        foreach (string chunk in Chunk(piece, maxChars))
        {
            result.Add(chunk);
        }
    }

    /// <summary>超长句退化为按空白切, 再不行就按长度硬切 (宁可断在词中, 也不能整段被模型截断)</summary>
    private static IEnumerable<string> Chunk(string piece, int maxChars)
    {
        if (piece.Length <= maxChars)
        {
            yield return piece;
            yield break;
        }

        int start = 0;
        while (start < piece.Length)
        {
            int length = Math.Min(maxChars, piece.Length - start);
            if (start + length < piece.Length)
            {
                int space = piece.LastIndexOf(' ', start + length - 1, length);
                if (space > start)
                {
                    length = space - start + 1;
                }
            }

            string chunk = piece.Substring(start, length).Trim();
            if (chunk.Length > 0)
            {
                yield return chunk;
            }

            start += length;
        }
    }
}
