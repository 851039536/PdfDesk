using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfDesk.Ocr;
using PdfDesk.Translation;
using Windows.ApplicationModel.DataTransfer;

namespace PdfDesk.App.Controls;

/// <summary>
/// 右侧译文栏：只负责展示与复制，翻译请求由 <c>PdfTabView</c> 发起。
/// </summary>
public sealed partial class TranslationPane : UserControl
{
    private bool _bilingual;

    public TranslationPane()
    {
        InitializeComponent();
    }

    /// <summary>当前是否为双语两栏模式</summary>
    public bool IsBilingual => _bilingual;

    /// <summary>用户点击「关闭」</summary>
    public event Action? CloseRequested;

    /// <summary>用户点击「重试」</summary>
    public event Action? RetryRequested;

    /// <summary>用户点击「翻译本页」</summary>
    public event Action? TranslatePageRequested;

    /// <summary>当前展示的译文（空串表示没有结果）</summary>
    public string Result => ResultText.Text ?? "";

    public string Source => SourceText.Text ?? "";

    public void SetEngine(string engine)
    {
        EngineText.Text = engine ?? "";
    }

    /// <summary>开始一次请求：显示原文与「翻译中…」，清空旧译文</summary>
    public void BeginBusy(string source, string status = "翻译中…")
    {
        ExitBilingual();
        SourceText.Text = source;
        SourceExpander.IsExpanded = source.Length <= 240;
        ResultText.Text = "";
        MetaText.Text = "";
        StatusText.Text = status;
        BusyBar.Visibility = Visibility.Visible;
        CopyButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        TranslatePageButton.IsEnabled = false;
    }

    /// <summary>双语模式：左原文右译文，整页一次请求。</summary>
    public void BeginBilingual(string source, string status)
    {
        _bilingual = true;
        BilingualGrid.Visibility = Visibility.Visible;
        SourceExpander.Visibility = Visibility.Collapsed;
        ResultText.Visibility = Visibility.Collapsed;
        BilingualSourceText.Text = source;
        BilingualTargetText.Text = "";
        SourceText.Text = "";
        MetaText.Text = "";
        StatusText.Text = status;
        BusyBar.Visibility = Visibility.Visible;
        CopyButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        TranslatePageButton.IsEnabled = false;
    }

    public void ShowBilingual(string translated, TranslateResult result)
    {
        BusyBar.Visibility = Visibility.Collapsed;
        BilingualTargetText.Text = translated;
        CopyButton.IsEnabled = translated.Length > 0;
        RetryButton.IsEnabled = true;
        TranslatePageButton.IsEnabled = true;

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.EngineName))
        {
            notes.Add(result.EngineName);
        }

        if (result.PromptTokens + result.CompletionTokens > 0)
        {
            notes.Add($"tokens {result.PromptTokens}+{result.CompletionTokens}");
        }

        if (result.Truncated)
        {
            notes.Add("译文可能被输出上限截断");
        }

        MetaText.Text = string.Join(" · ", notes);
        StatusText.Text = result.Echo ? "未得到目标语言译文" : "";
    }

    public void ExitBilingual()
    {
        if (!_bilingual)
        {
            return;
        }

        _bilingual = false;
        BilingualGrid.Visibility = Visibility.Collapsed;
        SourceExpander.Visibility = Visibility.Visible;
        ResultText.Visibility = Visibility.Visible;
        BilingualSourceText.Text = "";
        BilingualTargetText.Text = "";
    }

    /// <summary>展示成功结果；截断/疑似原文要如实标注，不能当成好译文</summary>
    public void ShowResult(TranslateResult result, string source)
    {
        ExitBilingual();
        BusyBar.Visibility = Visibility.Collapsed;
        SourceText.Text = source;
        SourceExpander.IsExpanded = false;
        ResultText.Text = result.Text;
        CopyButton.IsEnabled = result.Text.Length > 0;
        RetryButton.IsEnabled = true;
        TranslatePageButton.IsEnabled = true;

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.EngineName))
        {
            notes.Add(result.EngineName);
        }

        if (result.PromptTokens + result.CompletionTokens > 0)
        {
            notes.Add($"tokens {result.PromptTokens}+{result.CompletionTokens}");
        }

        if (result.Truncated)
        {
            notes.Add("译文可能被输出上限截断");
        }

        if (result.Echo)
        {
            notes.Add("模型似乎没有翻译，结果仍是原文");
        }

        MetaText.Text = string.Join(" · ", notes);
        StatusText.Text = result.Echo ? "未得到目标语言译文" : "";
    }

    /// <summary>展示识别结果：可复制、可翻译本页；空结果明确提示换清晰度/模型</summary>
    public void ShowOcr(OcrPageText page, string engine)
    {
        ExitBilingual();
        BusyBar.Visibility = Visibility.Collapsed;
        SourceExpander.IsExpanded = false;
        SourceText.Text = "";
        ResultText.Text = page.Text;
        CopyButton.IsEnabled = page.Text.Length > 0;
        RetryButton.IsEnabled = true;
        TranslatePageButton.IsEnabled = page.Text.Length > 0;

        string meta = $"{page.Lines.Count} 行 · {engine}";
        if (page.Text.Length == 0)
        {
            meta += " · 未识别到文字（可尝试 300 DPI 或更准的 Medium 模型）";
        }

        MetaText.Text = meta;
        StatusText.Text = "";
    }

    /// <summary>错误态：保留原文，清空译文，允许重试</summary>
    public void ShowError(string message, string source)
    {
        ExitBilingual();
        BusyBar.Visibility = Visibility.Collapsed;
        SourceText.Text = source;
        ResultText.Text = "";
        MetaText.Text = "";
        StatusText.Text = message;
        CopyButton.IsEnabled = false;
        RetryButton.IsEnabled = true;
        TranslatePageButton.IsEnabled = false;
    }

    public void ShowStatus(string status)
    {
        StatusText.Text = status;
    }

    /// <summary>结束忙碌态但保留当前文本/状态（整篇识别结束时用）。</summary>
    public void EndBusy()
    {
        BusyBar.Visibility = Visibility.Collapsed;
    }

    public void Clear()
    {
        ExitBilingual();
        BusyBar.Visibility = Visibility.Collapsed;
        SourceText.Text = "";
        ResultText.Text = "";
        MetaText.Text = "";
        StatusText.Text = "";
        EngineText.Text = "";
        CopyButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        TranslatePageButton.IsEnabled = false;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        string text = _bilingual ? BilingualTargetText.Text : ResultText.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            StatusText.Text = $"已复制 {text.Length} 字";
        }
        catch (Exception ex)
        {
            StatusText.Text = "复制失败：" + ex.Message;
        }
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();

    private void OnTranslatePageClick(object sender, RoutedEventArgs e) => TranslatePageRequested?.Invoke();

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
