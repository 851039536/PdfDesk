using PdfDesk.Rendering;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;
using Sdcb.SimdPaddleOCR.ModelProvider;

namespace PdfDesk.Ml.Ocr;

/// <summary>识别模型档位（Tiny 内置，Medium 需下载）。</summary>
public enum OcrModelProfile
{
    Tiny = 0,
    Medium = 1,
}

/// <summary>
/// OCR 引擎的进程内单例：懒加载、档位切换、串行推理。
///
/// - 模型来自 NuGet 嵌入资源（Tiny）或本地文件（Medium），识别完全离线；
/// - 切换只登记请求，下一次识别才真正加载/释放引擎；
/// - 推理在同一把锁内完成，避免切换档位时 Dispose 掉另一线程正在用的引擎；
/// - 空闲一段时间由 App 调用 <see cref="ReleaseIfIdle"/> 释放内存（Tiny 首次加载约几百毫秒）。
/// </summary>
public sealed class OcrEngine : IDisposable
{
    public static OcrEngine Shared { get; } = new();

    private readonly object _gate = new();
    private PaddleOcrAll? _ocr;
    private OcrModelProfile _loadedProfile;
    private OcrModelProfile _requestedProfile = OcrModelProfile.Tiny;
    private string? _mediumDirectory;
    private DateTime _lastUsedUtc = DateTime.UtcNow;

    /// <summary>状态提示（可能在后台线程触发，订阅方需自行切回 UI 线程）</summary>
    public event Action<string>? StatusChanged;

    /// <summary>用户请求的档位（设置界面勾选状态以此为准）</summary>
    public OcrModelProfile RequestedProfile => _requestedProfile;

    /// <summary>当前是否已加载引擎（设置界面「释放识别模型」按钮用）</summary>
    public bool IsLoaded
    {
        get
        {
            lock (_gate)
            {
                return _ocr is not null;
            }
        }
    }

    /// <summary>识别结果缓存使用的引擎标识（档位/版本变化时缓存必须失效）</summary>
    public string EngineIdFor(OcrModelProfile profile)
        => profile == OcrModelProfile.Medium ? "paddle-medium@3.0.0" : "paddle-tiny@3.0.0";

    /// <summary>登记要用的档位；<paramref name="mediumDirectory"/> 为 Medium 四个模型文件所在目录。</summary>
    public void SetProfile(OcrModelProfile profile, string? mediumDirectory = null)
    {
        lock (_gate)
        {
            _requestedProfile = profile;
            _mediumDirectory = mediumDirectory;
        }
    }

    public static string DisplayName(OcrModelProfile profile)
        => profile == OcrModelProfile.Medium ? "高精度 (Medium)" : "快速 (Tiny)";

    /// <summary>
    /// 识别一张 BGRA 位图。整个「取引擎 + 推理」过程持有锁：
    /// 否则切换档位时 Dispose 可能正好在另一线程 Run 的中途释放引擎内存。
    /// </summary>
    public PaddleOcrResult Recognize(TilePixels pixels, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            PaddleOcrAll ocr = EnsureLoadedLocked();
            cancellationToken.ThrowIfCancellationRequested();
            _lastUsedUtc = DateTime.UtcNow;
            return ocr.Run(
                pixels.Pixels,
                pixels.Width,
                pixels.Height,
                pixels.Stride,
                ImagePixelFormat.Bgra32);
        }
    }

    /// <summary>释放引擎占用的内存（切换档位或长时间空闲后调用）。</summary>
    public void Release()
    {
        lock (_gate)
        {
            _ocr?.Dispose();
            _ocr = null;
        }
    }

    /// <summary>空闲超过 <paramref name="idle"/> 才释放，避免用户翻几页就反复加载模型。</summary>
    public bool ReleaseIfIdle(TimeSpan idle)
    {
        lock (_gate)
        {
            if (_ocr is null || DateTime.UtcNow - _lastUsedUtc < idle)
            {
                return false;
            }

            _ocr.Dispose();
            _ocr = null;
            return true;
        }
    }

    private PaddleOcrAll EnsureLoadedLocked()
    {
        OcrModelProfile wanted = _requestedProfile;
        if (_ocr is not null && _loadedProfile == wanted)
        {
            return _ocr;
        }

        if (_ocr is not null)
        {
            StatusChanged?.Invoke("正在切换识别模型…");
            _ocr.Dispose();
            _ocr = null;
        }
        else
        {
            StatusChanged?.Invoke("正在加载识别引擎…");
        }

        var options = new PaddleOcrOptions
        {
            // 两个 bundle 都带 CLS 方向分类模型，倒置的扫描页也能先转正再识别
            UseDirectionClassification = true,
            // 阅读器要求滚动流畅：留一半 CPU 给渲染/UI（默认最多 4 路 worker）
            LineWorkerCount = Math.Min(2, Math.Max(1, Environment.ProcessorCount / 2)),
            // 按像素间距补空格会让 token 拼接与 Text 不一致；行框精度比空格更重要
            SpaceGapRatio = 0,
        };

        _ocr = wanted == OcrModelProfile.Medium
            ? LoadMedium(options)
            : PaddleOcrAll.Load(ChineseV6TinyModels.Default, options);
        _loadedProfile = wanted;
        _lastUsedUtc = DateTime.UtcNow;
        StatusChanged?.Invoke($"识别引擎就绪（{DisplayName(wanted)}）");
        return _ocr;
    }

    private PaddleOcrAll LoadMedium(PaddleOcrOptions options)
    {
        string directory = _mediumDirectory
            ?? throw new InvalidOperationException("尚未下载 Medium 识别模型，请先在「翻译与识别」设置中下载。");

        string detection = Path.Combine(directory, "detection.onnx");
        string classification = Path.Combine(directory, "classification.onnx");
        string recognition = Path.Combine(directory, "recognition.onnx");
        string dictionary = Path.Combine(directory, "ppocr_keys.txt");

        foreach (string path in (string[])[detection, classification, recognition, dictionary])
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"Medium 识别模型缺少文件：{Path.GetFileName(path)}。请在设置中重新下载。", path);
            }
        }

        return PaddleOcrAll.Load(detection, classification, recognition, dictionary, options);
    }

    public void Dispose() => Release();
}
