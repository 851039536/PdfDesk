namespace PdfDesk.Ml;

/// <summary>
/// 识别/离线翻译用到的模型与缓存目录（默认 %LOCALAPPDATA%\PdfDesk）。
/// App 启动时把 <see cref="Root"/> 指向 <c>AppStateStore.Directory</c>，测试可指向临时目录。
/// </summary>
public static class OcrMediaPaths
{
    private static string _root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdfDesk");

    public static string Root
    {
        get => _root;
        set => _root = value;
    }

    /// <summary>OCR 结果缓存目录</summary>
    public static string CacheDirectory => Path.Combine(_root, "ocr");

    /// <summary>识别模型根目录</summary>
    public static string ModelRoot => Path.Combine(_root, "models", "ocr");

    /// <summary>Medium 模型四个文件的目录（detection/classification/recognition/ppocr_keys）</summary>
    public static string MediumModelDirectory => Path.Combine(ModelRoot, "medium");

    /// <summary>离线翻译包根目录</summary>
    public static string TranslationModelRoot => Path.Combine(_root, "models", "translate");
}
