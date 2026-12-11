using System.Text;

namespace PdfDesk.Translation;

/// <summary>
/// 离线 NMT 输出的清理（纯函数）。
///
/// OPUS-MT 在**没有句末标点的短片段**上会进入贪心复读：`host` → `主机主机`、
/// `pdf` → `pdf pdf pdf …`（直到 token 上限）、`test` → `测试测试测试`。
/// 这是模型的解码行为，不是方向或缓存错误。这里做两件事：
/// 1. 如果整段输出是同一个块的重复（允许块之间有空白），只保留一块；
/// 2. 去掉中文标点前多余的空格（`配置 。` → `配置。`）。
///
/// 只处理「整段都是重复」的情况，不会删掉正常的叠词（如「渐渐」「非常非常」——
/// 它们不是同一块的严格周期重复）。
/// </summary>
public static class OfflineTextCleaner
{
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string collapsed = CollapseWholeRepetition(text);
        return NormalizePunctuationSpacing(collapsed).Trim();
    }

    /// <summary>
    /// 整段是同一块的重复时只保留一块；不是严格周期重复则原样返回。
    /// 比较时忽略空白，因此 `pdf pdf pdf` 也能被识别成 `pdf` 重复。
    /// </summary>
    public static string CollapseWholeRepetition(string text)
    {
        var compact = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c))
            {
                compact.Append(c);
            }
        }

        string value = compact.ToString();
        if (value.Length < 2)
        {
            return text;
        }

        int period = SmallestPeriod(value);
        // 只合并「块长 ≥ 2」的重复：单字周期是正常叠词（渐渐/哈哈），不能删。
        if (period >= 2 && period < value.Length && value.Length % period == 0)
        {
            return value[..period];
        }

        return text;
    }

    /// <summary>最小周期（KMP 前缀函数）；不存在时返回 0。</summary>
    private static int SmallestPeriod(string value)
    {
        int n = value.Length;
        var prefix = new int[n];
        for (int i = 1; i < n; i++)
        {
            int j = prefix[i - 1];
            while (j > 0 && value[i] != value[j])
            {
                j = prefix[j - 1];
            }

            if (value[i] == value[j])
            {
                j++;
            }

            prefix[i] = j;
        }

        return n - prefix[n - 1];
    }

    /// <summary>去掉中文标点前、开括号后的多余空格。</summary>
    public static string NormalizePunctuationSpacing(string text)
    {        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == ' ' && builder.Length > 0)
            {
                char previous = builder[^1];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (IsNoSpaceBefore(next) || IsNoSpaceAfter(previous))
                {
                    continue;
                }
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 是否含有「连续重复的块」（块长 ≥ 2），例如 `安安装安装` 里的两个 `安装`。
    /// 用于决定是否要把原句补上句末标点再翻一次——这是 OPUS-MT 短片段复读的常见触发条件。
    /// </summary>
    public static bool HasImmediateRepeat(string text)
    {
        string value = text ?? "";
        for (int start = 0; start < value.Length; start++)
        {
            for (int length = 2; start + length * 2 <= value.Length; length++)
            {
                bool equal = true;
                for (int i = 0; i < length; i++)
                {
                    if (value[start + i] != value[start + length + i])
                    {
                        equal = false;
                        break;
                    }
                }

                if (equal)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>给没有句末标点的片段补一个（中文用「。」，其余用「.」）。</summary>
    public static string EnsureTerminalPunctuation(string text)
    {
        string trimmed = (text ?? "").TrimEnd();
        if (trimmed.Length == 0)
        {
            return "";
        }

        char last = trimmed[^1];
        if (last is '.' or '!' or '?' or '。' or '！' or '？' or '；' or ';' or '…' or ':' or '：')
        {
            return trimmed;
        }

        bool cjk = last is >= '\u4E00' and <= '\u9FFF';
        return trimmed + (cjk ? "。" : ".");
    }

    private static bool IsNoSpaceBefore(char c) =>
        c is '。' or '，' or '、' or '；' or '：' or '？' or '！' or '）' or '》' or '」'
            or '.' or ',' or ';' or ':' or '?' or '!' or ')' or ']' or '}' or '%';

    private static bool IsNoSpaceAfter(char c) =>
        c is '(' or '[' or '{' or '（' or '【' or '《' or '「' or '『';
}
