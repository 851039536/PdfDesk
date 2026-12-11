namespace PdfDesk.Translation;

/// <summary>离线翻译包的方向（每个方向是独立的 OPUS-MT 模型）。</summary>
public enum OfflineDirection
{
    /// <summary>英文 → 简体中文</summary>
    EnZh,

    /// <summary>简体中文 → 英文</summary>
    ZhEn,
}

/// <summary>一次离线翻译的执行计划: 方向 + 已切好的句子 + 译文拼接方式。</summary>
public sealed record OfflinePlan(OfflineDirection Direction, IReadOnlyList<string> Sentences, string Joiner);

/// <summary>
/// 离线翻译引擎的抽象（实现在 PdfDesk.Ml，Core 不依赖 ONNX）。
/// 路由只通过它判断「包/bundle 是否可用」并执行，避免 Core 为了测试而拖入 20 MB 原生库。
/// </summary>
public interface IOfflineTranslation
{
    /// <summary>该方向是否可用（模型文件已安装或已内嵌）</summary>
    bool IsInstalled(OfflineDirection direction);

    /// <summary>执行离线翻译；实现方负责串行化与异常转成 <see cref="TranslateResult"/></summary>
    Task<TranslateResult> TranslateAsync(OfflinePlan plan, CancellationToken cancellationToken);

    /// <summary>释放已加载的模型（删除包之前必须调用，否则 Windows 会锁住目录）</summary>
    void Release();
}
