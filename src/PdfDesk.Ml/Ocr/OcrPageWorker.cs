using System.Collections.Concurrent;
using PdfDesk.Ocr;
using PdfDesk.Pdf;
using PdfDesk.Rendering;

namespace PdfDesk.Ml.Ocr;

/// <summary>一次识别请求：页号 + 清晰度 + 模型档位。</summary>
public sealed record OcrRequest(int PageIndex, int Dpi, OcrModelProfile Profile);

/// <summary>
/// 每标签一个的识别 worker：自己打开一份 <see cref="PdfDocument"/>、自己渲染、排队识别。
///
/// 为什么必须是独立线程 + 独立文档：
/// - PDFium 文档线程亲和，渲染/取页信息都只能在打开它的线程上做；
/// - 识别引擎是 CPU 密集型，不能占用 UI 线程，也不应该挤进唯一渲染 worker（会让翻页变慢）；
/// - 栅格化在 <c>PdfiumGate</c> 内完成，推理在锁外，尽量缩短与可见瓦片抢锁的时间。
/// </summary>
public sealed class OcrPageWorker : IDisposable
{
    private readonly string _path;
    private readonly string? _password;
    private readonly BlockingCollection<OcrRequest> _queue = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private bool _disposed;

    /// <summary>识别完成（在 worker 线程触发，订阅方负责切回 UI 线程）</summary>
    public event Action<OcrPageText>? Completed;

    /// <summary>识别失败（页号 -1 表示整份文档打不开）</summary>
    public event Action<int, Exception>? Failed;

    /// <summary>状态提示（加载引擎/正在识别）</summary>
    public event Action<string>? Status;

    public OcrPageWorker(string path, string? password)
    {
        _path = path;
        _password = password;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "PdfDesk OCR",
        };
        _thread.Start();
    }

    public void Enqueue(int pageIndex, int dpi, OcrModelProfile profile)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _queue.Add(new OcrRequest(pageIndex, dpi, profile));
        }
        catch (InvalidOperationException)
        {
            // 队列已关闭（标签正在关闭）
        }
    }

    private void Loop()
    {
        PdfDocument? document = null;
        TileRenderer? renderer = null;
        try
        {
            document = PdfDocument.Open(_path, _password);
            renderer = new TileRenderer();

            try
            {
                foreach (OcrRequest request in _queue.GetConsumingEnumerable(_cts.Token))
                {
                    if (_cts.IsCancellationRequested)
                    {
                        break;
                    }

                    try
                    {
                        OcrPageText result = Process(document, renderer, request);
                        Completed?.Invoke(result);
                    }
                    catch (OperationCanceledException)
                    {
                        // 关闭标签/取消整篇识别
                    }
                    catch (Exception ex)
                    {
                        Failed?.Invoke(request.PageIndex, ex);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 同上
            }
        }
        catch (Exception ex)
        {
            // 文档打不开（被删除/密码变化/原生错误）
            Failed?.Invoke(-1, ex);
        }
        finally
        {
            renderer?.Dispose();
            document?.Dispose();
        }
    }

    private OcrPageText Process(PdfDocument document, TileRenderer renderer, OcrRequest request)
    {
        if ((uint)request.PageIndex >= (uint)document.PageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "页号超出文档范围。");
        }

        PdfPageInfo page = document.Pages[request.PageIndex];
        (int width, int height, double scale) = OcrGeometry.RenderSize(
            page.WidthPoints, page.HeightPoints, request.Dpi);

        TilePixels? pixels = renderer.RenderWholePage(document, request.PageIndex, width, height);
        if (pixels is null)
        {
            throw new InvalidOperationException($"第 {request.PageIndex + 1} 页渲染失败，无法识别。");
        }

        OcrEngine.Shared.SetProfile(request.Profile, OcrMediaPaths.MediumModelDirectory);
        Status?.Invoke($"识别第 {request.PageIndex + 1} 页…");

        var result = OcrEngine.Shared.Recognize(pixels, _cts.Token);
        var lines = new List<OcrLine>(result.Lines.Length);
        foreach (var line in result.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
            {
                continue;
            }

            var box = line.Box;
            double left = Math.Min(Math.Min(box.X1, box.X2), Math.Min(box.X3, box.X4));
            double top = Math.Min(Math.Min(box.Y1, box.Y2), Math.Min(box.Y3, box.Y4));
            double right = Math.Max(Math.Max(box.X1, box.X2), Math.Max(box.X3, box.X4));
            double bottom = Math.Max(Math.Max(box.Y1, box.Y2), Math.Max(box.Y3, box.Y4));

            OcrUserBox user = OcrGeometry.ImageBoxToUserSpace(
                left, top, right, bottom, scale, page);

            lines.Add(new OcrLine(
                line.Text.Trim(), line.RecognitionScore,
                user.Left, user.Bottom, user.Right, user.Top));
        }

        return new OcrPageText(request.PageIndex, OcrReadingOrder.Sort(lines));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts.Cancel();
            _queue.CompleteAdding();
        }
        catch
        {
            // 已释放
        }

        _thread.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
        _cts.Dispose();
    }
}
