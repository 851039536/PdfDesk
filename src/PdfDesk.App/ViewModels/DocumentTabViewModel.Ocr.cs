using PdfDesk.Ml;
using PdfDesk.Ml.Ocr;
using PdfDesk.Ocr;
using PdfDesk.Pdf;

namespace PdfDesk.App.ViewModels;

/// <summary>
/// 文档标签的识别部分：懒创建 worker / 缓存，页面关闭时统一释放。
/// 识别结果只保留文本与行框，位图在 worker 内部用完即弃。
/// </summary>
public sealed partial class DocumentTabViewModel
{
    private readonly Dictionary<int, TaskCompletionSource<OcrPageText>> _ocrWaiters = new();
    private OcrPageWorker? _ocrWorker;
    private OcrStore? _ocrStore;
    private OcrModelProfile _ocrProfile = OcrModelProfile.Tiny;
    private int _ocrDpi = 200;
    private long _ocrStampLength = -1;
    private DateTime _ocrStampWriteUtc;
    private bool _ocrDisposed;
    private CancellationTokenSource? _documentOcrCts;
    private bool _documentOcrRunning;

    /// <summary>整篇识别进度（done, total；done 为 -1 表示任务结束）</summary>
    public event Action<int, int>? OcrProgress;

    /// <summary>整篇识别是否正在运行</summary>
    public bool IsDocumentOcrRunning => _documentOcrRunning;

    /// <summary>取消整篇识别（已识别的页保留并落盘）</summary>
    public void CancelDocumentOcr() => _documentOcrCts?.Cancel();

    /// <summary>识别状态（已在 UI 线程触发）</summary>
    public event Action<string>? OcrStatus;

    /// <summary>某一页识别完成（已在 UI 线程触发）</summary>
    public event Action<int>? OcrPageReady;

    /// <summary>当前档位的展示名（译文栏标题用）</summary>
    public string OcrEngineLabel => "PaddleOCR · " + OcrEngine.DisplayName(CurrentOcrProfile).Split(' ')[0];

    private OcrModelProfile CurrentOcrProfile =>
        string.Equals(_store.Settings.OcrModelProfile, "Medium", StringComparison.OrdinalIgnoreCase)
            ? OcrModelProfile.Medium
            : OcrModelProfile.Tiny;

    /// <summary>
    /// 取一页的识别结果：命中缓存直接返回，否则排队给 worker。
    /// 取消只影响等待方，已排队的识别会完成并写入缓存（下次直接命中）。
    /// </summary>
    public Task<OcrPageText> RecognizePageAsync(int pageIndex, CancellationToken cancellationToken)
    {
        if (_ocrDisposed)
        {
            return Task.FromCanceled<OcrPageText>(cancellationToken);
        }

        if ((uint)pageIndex >= (uint)Document.PageCount)
        {
            return Task.FromException<OcrPageText>(
                new ArgumentOutOfRangeException(nameof(pageIndex), "页号超出文档范围。"));
        }

        EnsureOcrStore();
        if (_ocrStore!.TryGet(pageIndex, out OcrPageText? cached) && cached is not null)
        {
            App.Log($"ocr page {pageIndex + 1} cached");
            return Task.FromResult(cached);
        }

        EnsureOcrWorker();
        App.Log($"ocr page {pageIndex + 1} enqueued profile={_ocrProfile} dpi={_ocrDpi}");
        var waiter = new TaskCompletionSource<OcrPageText>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ocrWaiters[pageIndex] = waiter;
        _ocrWorker!.Enqueue(pageIndex, _ocrDpi, _ocrProfile);

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => _dispatcher.TryEnqueue(() =>
            {
                if (_ocrWaiters.Remove(pageIndex, out TaskCompletionSource<OcrPageText>? pending))
                {
                    pending.TrySetCanceled(cancellationToken);
                }
            }));
        }

        return waiter.Task;
    }

    /// <summary>是否已有文字层（扫描件判断/整篇识别跳过用）。结果按页缓存。</summary>
    public bool HasTextLayer(int pageIndex)    {
        if ((uint)pageIndex >= (uint)Document.PageCount)
        {
            return false;
        }

        try
        {
            using PdfTextPage page = Document.CreateTextPage(pageIndex);
            return page.CharCount > 0;
        }
        catch (Exception ex)
        {
            App.Log("HasTextLayer failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>已缓存的识别页数（设置/状态展示用）</summary>
    public int OcrCachedPageCount => _ocrStore?.Count ?? 0;

    /// <summary>
    /// 整篇识别：按页顺序串行排队，跳过已有文字层的页与已识别页；
    /// 每 10 页落盘一次，取消/关标签时已识别的页仍保留，重启后不必重识别。
    /// </summary>
    public async Task StartDocumentOcrAsync()
    {
        if (_documentOcrRunning || _ocrDisposed)
        {
            return;
        }

        _documentOcrRunning = true;
        _documentOcrCts = new CancellationTokenSource();
        CancellationToken token = _documentOcrCts.Token;
        int total = PageCount;
        int done = 0;

        try
        {
            EnsureOcrStore();
            OcrStatus?.Invoke($"开始识别全文（共 {total} 页）…");

            for (int page = 0; page < total; page++)
            {
                token.ThrowIfCancellationRequested();

                if (_store.Settings.OcrSkipTextPages && HasTextLayer(page))
                {
                    done++;
                    OcrProgress?.Invoke(done, total);
                    continue;
                }

                if (_ocrStore!.TryGet(page, out _))
                {
                    done++;
                    OcrProgress?.Invoke(done, total);
                    continue;
                }

                try
                {
                    await RecognizePageAsync(page, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    App.Log($"ocr page {page + 1} failed: {ex.Message}");
                }

                done++;
                OcrProgress?.Invoke(done, total);
                if (done % 10 == 0)
                {
                    _ocrStore!.Flush();
                }
            }

            OcrStatus?.Invoke($"识别完成：{done}/{total} 页，已可搜索");
        }
        catch (OperationCanceledException)
        {
            OcrStatus?.Invoke($"识别已取消（已完成 {done}/{total} 页）");
        }
        finally
        {
            _ocrStore?.Flush();
            _documentOcrRunning = false;
            _documentOcrCts?.Dispose();
            _documentOcrCts = null;
            OcrProgress?.Invoke(-1, total);
        }
    }

    private void EnsureOcrStore()
    {
        var info = new FileInfo(_path);
        long length = info.Exists ? info.Length : 0;
        DateTime writeUtc = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
        OcrModelProfile profile = CurrentOcrProfile;
        int dpi = _store.Settings.OcrDpi;

        if (_ocrStore is not null
            && _ocrProfile == profile
            && _ocrDpi == dpi
            && _ocrStampLength == length
            && _ocrStampWriteUtc == writeUtc)
        {
            return;
        }

        _ocrStore?.Flush();
        _ocrStore = new OcrStore(
            _store.Directory, _path, length, writeUtc, Document.PageCount,
            OcrEngine.Shared.EngineIdFor(profile), dpi);
        _ocrProfile = profile;
        _ocrDpi = dpi;
        _ocrStampLength = length;
        _ocrStampWriteUtc = writeUtc;
    }

    private void EnsureOcrWorker()
    {
        if (_ocrWorker is not null)
        {
            return;
        }

        var worker = new OcrPageWorker(_path, _password);
        worker.Completed += OnOcrPageCompleted;
        worker.Failed += OnOcrPageFailed;
        worker.Status += OnOcrWorkerStatus;
        _ocrWorker = worker;
    }

    private void OnOcrPageCompleted(OcrPageText page)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_ocrDisposed)
            {
                return;
            }

            _ocrStore?.Put(page);
            if (_ocrWaiters.Remove(page.PageIndex, out TaskCompletionSource<OcrPageText>? waiter))
            {
                waiter.TrySetResult(page);
            }

            OcrPageReady?.Invoke(page.PageIndex);
        });
    }

    private void OnOcrPageFailed(int pageIndex, Exception exception)
    {
        App.Log($"ocr failed page={pageIndex + 1}: {exception}");
        _dispatcher.TryEnqueue(() =>
        {
            if (_ocrDisposed)
            {
                return;
            }

            if (pageIndex >= 0 && _ocrWaiters.Remove(pageIndex, out TaskCompletionSource<OcrPageText>? waiter))
            {
                waiter.TrySetException(exception);
            }
            else if (pageIndex < 0)
            {
                // 文档打不开：把所有等待者一起失败，别让 UI 永远等
                foreach (TaskCompletionSource<OcrPageText> pending in _ocrWaiters.Values)
                {
                    pending.TrySetException(exception);
                }

                _ocrWaiters.Clear();
            }

            OcrStatus?.Invoke("识别失败：" + exception.Message);
        });
    }

    private void OnOcrWorkerStatus(string status)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (!_ocrDisposed)
            {
                OcrStatus?.Invoke(status);
            }
        });
    }

    /// <summary>把已识别的页写盘（整篇识别每 10 页调用一次，关闭标签时必须调用）。</summary>
    public void FlushOcrCache() => _ocrStore?.Flush();

    private void DisposeOcr()
    {
        if (_ocrDisposed)
        {
            return;
        }

        _ocrDisposed = true;
        _documentOcrCts?.Cancel();
        _documentOcrCts?.Dispose();
        _documentOcrCts = null;
        foreach (TaskCompletionSource<OcrPageText> waiter in _ocrWaiters.Values)
        {
            waiter.TrySetCanceled();
        }

        _ocrWaiters.Clear();
        _ocrStore?.Flush();
        if (_ocrWorker is not null)
        {
            _ocrWorker.Completed -= OnOcrPageCompleted;
            _ocrWorker.Failed -= OnOcrPageFailed;
            _ocrWorker.Status -= OnOcrWorkerStatus;
            _ocrWorker.Dispose();
            _ocrWorker = null;
        }
    }
}
