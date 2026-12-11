namespace PdfDesk.Translation;

/// <summary>一次翻译由谁执行: 本机离线模型, 还是 OpenAI 兼容接口 (云端或用户自建端点)。</summary>
public enum TranslationEngine
{
    /// <summary>本机 OPUS-MT int8 离线模型 (中↔英)</summary>
    Offline,

    /// <summary>OpenAI 兼容接口 (官方端点或用户自建的本机服务)</summary>
    Remote,
}

/// <summary>
/// 已解析好的翻译执行计划: 路由结果 + 真正要发的文本/目标语言/凭据。
/// 计划只由 <see cref="TranslationRouter.TryPrepare"/> 产生, 调用方不得自行拼装。
/// </summary>
public sealed record TranslationPlan(
    TranslationEngine Engine,
    OfflinePlan? Offline,
    string Text,
    string Target,
    string Model,
    string ApiKey,
    string BaseUrl)
{
    /// <summary>
    /// 对外的引擎标识。云端与自建端点分开命名, 便于界面判断文字到底有没有出本机。
    /// </summary>
    public string EngineName => Engine == TranslationEngine.Offline
        ? "offline-opus-mt"
        : (TranslateClient.IsCustomEndpoint(BaseUrl) ? "openai-compatible" : "cloud-deepseek");
}

/// <summary>
/// 路由失败: <see cref="Message"/> 可直接展示, <see cref="Code"/> 是给 UI 分流用的稳定错误码。
/// </summary>
public readonly record struct TranslationRouteError(string Message, string Code)
{
    public const string EmptyText = "empty_text";
    public const string TargetNotSupported = "target_not_supported";
    public const string OfflinePackMissing = "offline_pack_missing";
    public const string SourceLanguageMismatch = "source_language_mismatch";
    public const string EndpointInvalid = "endpoint_invalid";
    public const string CloudConsentMissing = "cloud_consent_missing";
    public const string CloudNotConfigured = "cloud_not_configured";
}

/// <summary>
/// 翻译路由的唯一来源 (译文栏与未来任何调用方共用)。
///
/// 为什么必须抽出来: 「离线还是云端」的判断同时承载了三条隐私规则 ——
/// 离线模式永不回退云端、官方端点需要单独的联网同意、接口地址非法绝不静默回退。
/// 一旦 UI 与其它入口各写一份, 就会出现「界面里不出网、别的入口却把文字发给云端」的事故。
///
/// 本类只做决策, 不发请求; 执行统一走 <see cref="RunAsync"/>。
/// </summary>
public static class TranslationRouter
{
    /// <summary>
    /// 目标语言是否落在离线包能力范围内（中文或英文）。
    /// </summary>
    public static bool IsOfflineTargetSupported(string? target)
    {
        string value = target?.Trim() ?? "";
        return value.Contains('中')
               || value.Contains("English", StringComparison.OrdinalIgnoreCase)
               || value.Contains("英文", StringComparison.Ordinal);
    }

    /// <summary>
    /// 生成执行计划。
    /// <paramref name="target"/> 是配置里的目标语言 (可为「自动」); 实际方向由
    /// <see cref="TranslationDirectionResolver.ResolveDirection"/> 统一解析。
    /// </summary>
    public static bool TryPrepare(
        string text, string target, TranslationSettings settings, IOfflineTranslation? offline,
        out TranslationPlan plan, out TranslationRouteError error)
    {
        plan = null!;
        error = default;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = new TranslationRouteError("没有可翻译的文本。", TranslationRouteError.EmptyText);
            return false;
        }

        // 上限在客户端自身也有一份; 这里先截断是为了让方向判断与请求体长度一致
        string limited = TranslateClient.LimitInput(text, out _);
        var direction = TranslationDirectionResolver.ResolveDirection(limited, target);

        if (settings.PreferOffline)
        {
            // 离线模式没有任何回退路径: 包缺失或方向不支持都必须停住
            if (!IsOfflineTargetSupported(direction.Target))
            {
                error = new TranslationRouteError(
                    "离线翻译包只支持中文与英文互译，请把目标语言设为「自动」或中文/英文。",
                    TranslationRouteError.TargetNotSupported);
                return false;
            }

            OfflineDirection offlineDirection = direction.Target.Contains('中')
                ? OfflineDirection.EnZh
                : OfflineDirection.ZhEn;

            // 显式目标语言可能和原文方向冲突（例如目标是 English，却把英文原文交给中→英模型）：
            // 模型不会报错，只会把英文「翻译」成英文，用户看到的就是「怎么翻完还是英文」。
            // 明确拦下并提示改回「自动」，不要静默产出无意义的结果。
            bool sourceIsChinese = TranslationDirectionResolver.IsMostlyChinese(limited);
            if (offlineDirection == OfflineDirection.EnZh && sourceIsChinese)
            {
                error = new TranslationRouteError(
                    "原文看起来已是中文，离线包只支持英→中；请把目标语言设为「自动」或 English。",
                    TranslationRouteError.SourceLanguageMismatch);
                return false;
            }

            if (offlineDirection == OfflineDirection.ZhEn && !sourceIsChinese)
            {
                error = new TranslationRouteError(
                    "原文看起来不是中文，离线包只支持中→英；请把目标语言设为「自动」或简体中文。",
                    TranslationRouteError.SourceLanguageMismatch);
                return false;
            }

            if (offline is null || !offline.IsInstalled(offlineDirection))
            {
                error = new TranslationRouteError(
                    "离线翻译包未安装，请打开「翻译与识别」设置下载（离线模式不会把文字发到云端）。",
                    TranslationRouteError.OfflinePackMissing);
                return false;
            }

            var sentences = MarianText.SplitSentences(limited);
            if (sentences.Count == 0)
            {
                error = new TranslationRouteError("没有可翻译的文本。", TranslationRouteError.EmptyText);
                return false;
            }

            plan = new TranslationPlan(
                TranslationEngine.Offline,
                new OfflinePlan(offlineDirection, sentences, direction.Target.Contains('中') ? "" : " "),
                limited,
                direction.Target,
                "",
                "",
                "");
            return true;
        }

        string baseUrl = settings.BaseUrl?.Trim() ?? "";
        if (!TranslateClient.TryResolveEndpoint(baseUrl, out _))
        {
            // 非法地址不得回退官方端点: 用户填本机地址的本意是不出网
            error = new TranslationRouteError(
                "接口地址无效，请在「翻译与识别」设置中填写以 http:// 或 https:// 开头的地址。",
                TranslationRouteError.EndpointInvalid);
            return false;
        }

        bool custom = TranslateClient.IsCustomEndpoint(baseUrl);
        if (!custom)
        {
            // 官方端点 = 文字会离开本机，需要用户明确同意
            if (!settings.ConsentGiven)
            {
                error = new TranslationRouteError(
                    "尚未同意把文字发送到云端翻译，请先在「翻译与识别」设置中同意联网。",
                    TranslationRouteError.CloudConsentMissing);
                return false;
            }

            if (string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                error = new TranslationRouteError(
                    "未配置 API Key，请在「翻译与识别」设置中填写，或改用本机模型 / 离线模型。",
                    TranslationRouteError.CloudNotConfigured);
                return false;
            }
        }

        string model = string.IsNullOrWhiteSpace(settings.Model)
            ? TranslateClient.DefaultModel
            : settings.Model.Trim();

        plan = new TranslationPlan(
            TranslationEngine.Remote, null, limited, direction.Target, model, settings.ApiKey, baseUrl);
        return true;
    }

    /// <summary>执行计划; 异常与失败都已在各引擎内部转成 <see cref="TranslateResult"/></summary>
    public static Task<TranslateResult> RunAsync(
        TranslationPlan plan, IOfflineTranslation? offline, CancellationToken cancellationToken)
    {
        if (plan.Engine == TranslationEngine.Offline)
        {
            if (offline is null)
            {
                return Task.FromResult(TranslateResult.Fail("离线翻译组件未加载。", plan.EngineName));
            }

            return offline.TranslateAsync(plan.Offline!, cancellationToken);
        }

        return TranslateClient.TranslateAsync(
            plan.Text, plan.Target, plan.Model, plan.ApiKey, cancellationToken, plan.BaseUrl);
    }

    /// <summary>当前设置下会使用的引擎标识 (设置界面展示用, 不发起任何加载)</summary>
    public static string EngineNameForSettings(TranslationSettings settings)
        => settings.PreferOffline
            ? "offline-opus-mt"
            : (TranslateClient.IsCustomEndpoint(settings.BaseUrl) ? "openai-compatible" : "cloud-deepseek");
}
