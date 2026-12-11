namespace PdfDesk.Translation;

/// <summary>
/// 一次翻译所需的全部配置（从 <c>AppSettings</c> 组装，Key 是内存中的明文）。
/// Core 不依赖 App 的设置类，便于离线单测路由规则。
/// </summary>
public sealed record TranslationSettings(
    bool PreferOffline,
    string TargetLanguage,
    string BaseUrl,
    string Model,
    string ApiKey,
    bool ConsentGiven)
{
    /// <summary>默认目标语言：按原文自动判断中→英 / 英→中。</summary>
    public const string AutoTarget = "自动（中↔英）";
}
