using PdfDesk.Translation;

namespace PdfDesk.Ml.Translation;

/// <summary>
/// 本机离线翻译（OPUS-MT int8 ONNX）的入口，供 Core 的 <see cref="IOfflineTranslation"/> 调用。
///
/// 三个产品规则（与 SnipasteOCR 一致）：
/// - 只有中英互译：模型按方向训练，目标语言不是中文/英文时直接报错，不猜；
/// - 启用后绝不回退云端：包缺失或方向不支持时返回错误，而不是悄悄把文字发给接口；
/// - 引擎按方向缓存：每个方向 3 个 session 约 170 MB、首次加载约 1.7 秒，不能每句重建。
/// </summary>
public sealed class OfflineTranslationService : IOfflineTranslation, IDisposable
{
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _engineLock = new();
    private readonly Dictionary<OfflineDirection, MarianTranslator> _engines = [];

    public OfflineTranslationService(string root)
    {
        _root = root;
    }

    public bool IsInstalled(OfflineDirection direction)
        => OfflineTranslationManifest.IsInstalled(_root, direction);

    public async Task<TranslateResult> TranslateAsync(OfflinePlan plan, CancellationToken cancellationToken)
    {
        try
        {
            // 加载包含 3 个 session 的构建必须在后台线程：UI 线程同步加载会冻住窗口约 2 秒
            MarianTranslator engine = await Task.Run(() => GetEngine(plan.Direction), cancellationToken)
                .ConfigureAwait(false);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var parts = new List<string>(plan.Sentences.Count);
                int tokens = 0;
                foreach (string sentence in plan.Sentences)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (string text, int used) = engine.Translate(sentence);
                    text = OfflineTextCleaner.Clean(text);

                    // 仍留有块内复读（如「安安装安装」）：补句末标点再翻一次，通常能正常收尾。
                    if (OfflineTextCleaner.HasImmediateRepeat(text))
                    {
                        string retryInput = OfflineTextCleaner.EnsureTerminalPunctuation(sentence);
                        if (!string.Equals(retryInput, sentence, StringComparison.Ordinal))
                        {
                            (string retryText, int retryUsed) = engine.Translate(retryInput);
                            retryText = OfflineTextCleaner.Clean(retryText);
                            if (retryText.Length > 0 && !OfflineTextCleaner.HasImmediateRepeat(retryText))
                            {
                                text = retryText;
                                used += retryUsed;
                            }
                        }
                    }

                    if (text.Length > 0)
                    {
                        parts.Add(text);
                    }

                    tokens += used;
                }

                string joined = string.Join(plan.Joiner, parts).Trim();
                return joined.Length == 0
                    ? TranslateResult.Fail("离线模型没有返回译文。", "offline-opus-mt")
                    : new TranslateResult(true, joined, null, 0, tokens, EngineName: "offline-opus-mt");
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return TranslateResult.Fail("翻译已取消。", "offline-opus-mt");
        }
        catch (Exception ex)
        {
            // 模型损坏/内存不足/ONNX 原生库缺失：给可操作提示，日志由调用方写
            return TranslateResult.Fail($"离线翻译失败：{ex.Message}", "offline-opus-mt");
        }
    }

    private MarianTranslator GetEngine(OfflineDirection direction)
    {
        lock (_engineLock)
        {
            if (!_engines.TryGetValue(direction, out MarianTranslator? engine))
            {
                engine = new MarianTranslator(OfflineTranslationManifest.DirectoryOf(_root, direction));
                _engines[direction] = engine;
            }

            return engine;
        }
    }

    /// <summary>释放已加载的模型（删除离线包之前必须调用，否则 Windows 会锁住目录）</summary>
    public void Release()
    {
        lock (_engineLock)
        {
            foreach (MarianTranslator engine in _engines.Values)
            {
                engine.Dispose();
            }

            _engines.Clear();
        }
    }

    public void Dispose() => Release();
}
