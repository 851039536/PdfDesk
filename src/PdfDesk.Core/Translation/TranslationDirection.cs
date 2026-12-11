namespace PdfDesk.Translation;

/// <summary>本次翻译的最终方向（真正发给模型的目标语言 + 界面展示文案）。</summary>
public readonly record struct TranslationDirection(string Target, string Label, bool Auto);

/// <summary>
/// 翻译方向与「译文是不是原文」的判定（纯函数，供离线单测）。
/// 只覆盖中英方向判断，不是通用语言识别；显式配置的目标语言原样返回，不做猜测。
/// </summary>
public static class TranslationDirectionResolver
{
    /// <summary>
    /// 解析目标语言。配置为「自动」时按原文判断方向：中文原文 → English，英文原文 → 简体中文。
    /// </summary>
    public static TranslationDirection ResolveDirection(string text, string configuredTarget)
    {
        string configured = configuredTarget?.Trim() ?? "";
        bool auto = configured.Length == 0
            || configured.StartsWith("自动", StringComparison.Ordinal)
            || string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase);

        if (!auto)
        {
            return new TranslationDirection(configured, configured, false);
        }

        bool chinese = IsMostlyChinese(text);
        return chinese
            ? new TranslationDirection("English", "中文 → English", true)
            : new TranslationDirection("简体中文", "英文 → 简体中文", true);
    }

    /// <summary>
    /// 中英方向判断: 统计 CJK 字符与拉丁字母数量, 汉字数不少于字母数时视为中文。
    /// 纯数字/符号默认按英文处理（译文原样返回也无害）。只看前 4000 个有效字符。
    /// </summary>
    public static bool IsMostlyChinese(string text)
    {
        int cjk = 0, latin = 0;
        foreach (char c in text ?? "")
        {
            if (IsCjk(c))
            {
                cjk++;
            }
            else if (IsLatin(c))
            {
                latin++;
            }

            if (cjk + latin >= 4000)
            {
                break;
            }
        }

        return cjk > 0 && cjk >= latin;
    }

    /// <summary>
    /// 译文是否「看起来没翻」：目标是中文却一个汉字都没有，或目标是英文却几乎没有拉丁字母。
    ///
    /// 只用来触发一次强调指令的重发，不据此报错 —— 纯代码、URL、型号名本来就可能不产生目标语言字符。
    /// </summary>
    public static bool LooksLikeEcho(string source, string translated, string targetLanguage)
    {
        if (source.Length < 8 || string.IsNullOrWhiteSpace(translated))
        {
            return false;
        }

        string target = targetLanguage ?? "";
        int srcCjk = CountCjk(source), outCjk = CountCjk(translated);
        int srcLatin = CountLatin(source), outLatin = CountLatin(translated);

        if (target.Contains('中'))
        {
            return srcCjk == 0 && srcLatin >= 6 && outCjk == 0;
        }

        if (target.Contains("English", StringComparison.OrdinalIgnoreCase) ||
            target.Contains("英文", StringComparison.Ordinal))
        {
            return srcLatin == 0 && srcCjk >= 4 && outLatin < 3;
        }

        return false;
    }

    private static bool IsCjk(char c) => c is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF';

    private static bool IsLatin(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static int CountCjk(string text)
    {
        int n = 0;
        foreach (char c in text)
        {
            if (IsCjk(c))
            {
                n++;
            }
        }

        return n;
    }

    private static int CountLatin(string text)
    {
        int n = 0, seen = 0;
        foreach (char c in text)
        {
            if (IsLatin(c))
            {
                n++;
            }

            if (++seen >= 4000)
            {
                break;
            }
        }

        return n;
    }
}
