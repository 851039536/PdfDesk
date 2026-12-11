using System.Security.Cryptography;
using System.Text;
using PdfDesk.Storage;
using PdfDesk.Translation;

namespace PdfDesk.App.Services;

/// <summary>
/// 一次翻译尝试：要么拿到结果，要么在路由阶段被隐私/配置规则挡下（UI 据此弹同意框或设置框）。
/// </summary>
public sealed record TranslationAttempt(TranslateResult? Result, TranslationRouteError? RouteError)
{
    public bool Ok => Result is { Ok: true };
}

/// <summary>
/// 译文栏与设置界面共用的翻译门面：
/// 组装设置（解密 Key）→ 路由 → 执行 → 缓存，不直接接触任何 UI。
/// </summary>
public sealed class TranslationService
{
    private const int MaxCacheEntries = 200;

    private readonly AppStateStore _store;
    private readonly Dictionary<string, TranslateResult> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _cacheOrder = new();
    private IOfflineTranslation? _offline;

    public TranslationService(AppStateStore store)
    {
        _store = store;
    }

    /// <summary>离线包根目录：%LOCALAPPDATA%\PdfDesk\models\translate</summary>
    public string OfflineRoot => Path.Combine(_store.Directory, "models", "translate");

    /// <summary>原始设置（设置界面读取 OCR 等字段；修改后请走 UpdateSettings 落盘）</summary>
    public AppSettings Settings => _store.Settings;

    /// <summary>由 App 在 PdfDesk.Ml 可用后注入（P0 阶段为 null，离线模式会明确报错）</summary>
    public void SetOffline(IOfflineTranslation? offline) => _offline = offline;

    public void ReleaseOffline()
    {
        _offline?.Release();
        ClearCache();
    }

    /// <summary>当前设置（Key 已解密；解密失败按「未配置」处理）</summary>
    public TranslationSettings CurrentSettings()
    {
        AppSettings settings = _store.Settings;
        string apiKey = SecretStore.TryUnprotect(settings.TranslateApiKeyProtected, out string plain) ? plain : "";
        return new TranslationSettings(
            settings.PreferOfflineTranslation,
            settings.TranslateTargetLanguage,
            settings.TranslateBaseUrl,
            settings.TranslateModel,
            apiKey,
            settings.TranslateConsentGiven);
    }

    /// <summary>当前引擎标识（界面展示用，不加载任何模型）</summary>
    public string EngineLabelForSettings => TranslationRouter.EngineNameForSettings(CurrentSettings());

    public bool HasApiKey => SecretStore.TryUnprotect(_store.Settings.TranslateApiKeyProtected, out _);

    /// <summary>已保存 Key 的掩码（设置界面占位提示用），未保存时为空串</summary>
    public string ApiKeyMask => SecretStore.TryUnprotect(_store.Settings.TranslateApiKeyProtected, out string plain)
        ? SecretStore.MaskTail(plain)
        : "";

    /// <summary>离线包是否两个方向都已安装</summary>
    public bool IsOfflinePackInstalled => OfflineTranslationManifest.IsFullyInstalled(OfflineRoot);

    /// <summary>离线包总大小（界面文案用）</summary>
    public long OfflinePackBytes => OfflineTranslationManifest.TotalDownloadBytes;

    /// <summary>下载离线包（345 MB）；失败抛异常，由设置界面转成可读提示</summary>
    public Task DownloadOfflinePackAsync(IProgress<double>? progress, CancellationToken cancellationToken)
        => OfflineTranslationManifest.DownloadAsync(OfflineRoot, progress, cancellationToken);

    /// <summary>删除离线包：必须先释放已加载的引擎，否则 Windows 会锁住模型目录</summary>
    public void DeleteOfflinePack()
    {
        ReleaseOffline();
        OfflineTranslationManifest.Delete(OfflineRoot);
    }

    /// <summary>保存 API Key（DPAPI 加密）并清空缓存</summary>
    public void SetApiKey(string plain)
    {
        _store.Settings.TranslateApiKeyProtected = SecretStore.Protect(plain);
        SaveSettings();
    }

    public void SetConsent(bool consent)
    {
        _store.Settings.TranslateConsentGiven = consent;
        SaveSettings();
    }

    /// <summary>修改设置并立即落盘；翻译结果缓存随之失效（引擎/模型可能已变）</summary>
    public void UpdateSettings(Action<AppSettings> mutate)
    {
        mutate(_store.Settings);
        SaveSettings();
    }

    private void SaveSettings()
    {
        _store.SaveSettings();
        ClearCache();
    }

    public void ClearCache()
    {
        _cache.Clear();
        _cacheOrder.Clear();
    }

    /// <summary>翻译一段文本；被隐私规则挡下时返回 <see cref="TranslationAttempt.RouteError"/>，不抛异常</summary>
    public async Task<TranslationAttempt> TranslateAsync(string text, CancellationToken cancellationToken)
    {
        TranslationSettings settings = CurrentSettings();
        if (!TranslationRouter.TryPrepare(
                text, settings.TargetLanguage, settings, _offline,
                out TranslationPlan plan, out TranslationRouteError error))
        {
            return new TranslationAttempt(null, error);
        }

        string cacheKey = BuildCacheKey(plan);
        if (_cache.TryGetValue(cacheKey, out TranslateResult? cached))
        {
            return new TranslationAttempt(cached, null);
        }

        TranslateResult result = await TranslationRouter
            .RunAsync(plan, _offline, cancellationToken)
            .ConfigureAwait(false);

        if (result.Ok)
        {
            Remember(cacheKey, result);
        }

        return new TranslationAttempt(result, null);
    }

    /// <summary>
    /// 逐块翻译一页/一段长文本，用换行拼回。任何一块失败立即返回该错误；
    /// 任一块被截断/疑似原文时，合并结果保留这两个标记供界面提示。
    /// </summary>
    public async Task<TranslationAttempt> TranslateChunksAsync(
        IReadOnlyList<string> chunks,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        if (chunks.Count == 0)
        {
            return new TranslationAttempt(TranslateResult.Fail("没有可翻译的文本。"), null);
        }

        var parts = new List<string>(chunks.Count);
        int promptTokens = 0, completionTokens = 0;
        bool truncated = false, echo = false;
        string engine = "";

        for (int i = 0; i < chunks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TranslationAttempt attempt = await TranslateAsync(chunks[i], cancellationToken).ConfigureAwait(false);
            if (attempt.Result is not { Ok: true } result)
            {
                return attempt;
            }

            parts.Add(result.Text);
            promptTokens += result.PromptTokens;
            completionTokens += result.CompletionTokens;
            truncated |= result.Truncated;
            echo |= result.Echo;
            engine = result.EngineName;
            progress?.Report(i + 1);
        }

        return new TranslationAttempt(
            new TranslateResult(true, string.Join("\n", parts), null, promptTokens, completionTokens, truncated, echo, engine),
            null);
    }

    private static string BuildCacheKey(TranslationPlan plan)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plan.Text)));
        return $"{plan.EngineName}|{plan.BaseUrl}|{plan.Model}|{plan.Target}|{hash}";
    }

    private void Remember(string key, TranslateResult result)
    {
        if (!_cache.ContainsKey(key))
        {
            _cacheOrder.Enqueue(key);
        }

        _cache[key] = result;

        while (_cache.Count > MaxCacheEntries && _cacheOrder.Count > 0)
        {
            string oldest = _cacheOrder.Dequeue();
            _cache.Remove(oldest);
        }
    }
}
