namespace PdfDesk.Translation;

/// <summary>
/// 一次翻译的结果；失败时 <see cref="Error"/> 是可以直接展示给用户的中文提示。
/// </summary>
/// <remarks>
/// <see cref="Echo"/> 表示译文看起来仍是原文（模型没翻），界面要如实标注而不是当成好译文。
/// <see cref="EngineName"/> 供面板显示「文字到底去了哪里」：云端 / 本机接口 / 离线模型。
/// </remarks>
public sealed record TranslateResult(
    bool Ok,
    string Text,
    string? Error,
    int PromptTokens,
    int CompletionTokens,
    bool Truncated = false,
    bool Echo = false,
    string EngineName = "")
{
    public static TranslateResult Fail(string error, string engineName = "")
        => new(false, "", error, 0, 0, EngineName: engineName);
}
