using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfDesk.App.Services;
using PdfDesk.App.ViewModels;
using PdfDesk.Ocr;
using PdfDesk.Translation;
using Windows.System;

namespace PdfDesk.App.Views;

public sealed partial class PdfTabView : UserControl
{
    private readonly TranslationService? _translation;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _translationCts;
    private CancellationTokenSource? _ocrCts;
    private string? _lastQuery;
    private string? _lastTranslationSource;
    private bool _lastTranslationFromPage;
    private bool _lastWasOcr;
    private bool _bilingualMode;
    private bool _lastWasBilingual;
    private bool _suppressResultSelection;
    private long _lastProgressTick;

    public PdfTabView(DocumentTabViewModel viewModel, TranslationService? translation = null)
    {
        InitializeComponent();
        ViewModel = viewModel;
        _translation = translation;
        CanvasHost.SetViewModel(viewModel);
        CanvasHost.SetDark(viewModel.DarkReading);
        CanvasHost.ViewStateChanged += () => ViewStateChanged?.Invoke();
        viewModel.SearchHitActivated += OnSearchHitActivated;
        viewModel.OcrStatus += OnOcrStatus;
        viewModel.OcrProgress += OnOcrProgress;
        ResultList.ItemsSource = viewModel.SearchResults;

        TranslationView.CloseRequested += CloseTranslationPane;
        TranslationView.RetryRequested += () => _ = RetryTranslationAsync();
        TranslationView.TranslatePageRequested += () =>
            _ = (_bilingualMode ? TranslateBilingualPageAsync() : TranslatePageAsync());
    }

    public event Action? ViewStateChanged;

    /// <summary>译文栏需要打开设置（未配置 Key / 接口地址非法 / 离线包缺失）</summary>
    public event Action? SettingsRequested;

    public DocumentTabViewModel ViewModel { get; }

    /// <summary>译文栏是否可见</summary>
    public bool IsTranslationPaneOpen => TranslationView.Visibility == Visibility.Visible;

    /// <summary>
    /// Detaches from the document before the view-model is disposed: native text
    /// pages and GPU bitmaps must be released while the PDFium document is alive.
    /// </summary>
    public void Close()
    {
        ViewModel.SearchHitActivated -= OnSearchHitActivated;
        ViewModel.OcrStatus -= OnOcrStatus;
        ViewModel.OcrProgress -= OnOcrProgress;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _translationCts?.Cancel();
        _translationCts?.Dispose();
        _translationCts = null;
        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        _ocrCts = null;
        CanvasHost.Close();
    }

    private void OnSearchHitActivated(SearchHit hit)
    {
        ScrollToHit(hit);
    }

    /// <summary>Jumps to a hit and lands the matched line in view instead of the page top.</summary>
    private void ScrollToHit(SearchHit hit)
    {
        if (hit.Source == SearchSource.Ocr)
        {
            double offset = ViewModel.GetOcrLineOffsetInPage(hit.PageIndex, hit.OcrLineIndex);
            CanvasHost.SetOcrHighlight(hit.PageIndex, ViewModel.GetOcrLineHighlight(hit.PageIndex, hit.OcrLineIndex));
            CanvasHost.ScrollToPage(hit.PageIndex, offset);
            return;
        }

        CanvasHost.SetOcrHighlight(-1, null);
        double textOffset = ViewModel.GetCharOffsetInPage(hit.PageIndex, hit.CharIndex);
        CanvasHost.ScrollToPage(hit.PageIndex, textOffset);
    }

    public void ToggleSearch()
    {
        bool show = SearchBar.Visibility != Visibility.Visible;
        SearchBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
        }
    }

    public void FocusSearch()
    {
        SearchBar.Visibility = Visibility.Visible;
        SearchBox.Focus(FocusState.Programmatic);
    }

    public void MoveSearch(int direction)
    {
        SearchHit? hit = ViewModel.MoveSearch(direction);
        if (hit is null)
        {
            SearchStatus.Text = "无结果";
            return;
        }

        SelectResult(ViewModel.CurrentHitIndex);
        UpdateSearchStatus();
    }

    public void CopySelection() => CanvasHost.CopySelection();

    public void SelectAll() => CanvasHost.SelectAll();

    public void SavePosition() => ViewModel.SavePosition(CanvasHost.VerticalOffset);

    public void ZoomFitWidth() => CanvasHost.FitWidth();

    public void ZoomFitPage() => CanvasHost.FitPage();

    public void SetZoom(double zoom) => CanvasHost.SetZoom(zoom);

    public void ZoomIn() => CanvasHost.ZoomIn();

    public void ZoomOut() => CanvasHost.ZoomOut();

    public void Rotate() => CanvasHost.Rotate();

    public void ScrollToPage(int pageIndex) => CanvasHost.ScrollToPage(pageIndex);

    public double VerticalOffset => CanvasHost.VerticalOffset;

    public void SetDark(bool dark) => CanvasHost.SetDark(dark);

    /// <summary>开关右侧译文栏（不发起请求）</summary>
    public void ToggleTranslationPane()
    {
        if (IsTranslationPaneOpen)
        {
            CloseTranslationPane();
        }
        else
        {
            OpenTranslationPane();
        }
    }

    private void OpenTranslationPane()
    {
        PaneColumn.Width = new GridLength(380);
        TranslationView.Visibility = Visibility.Visible;
        TranslationView.SetEngine(_translation?.EngineLabelForSettings ?? "");
    }

    private void CloseTranslationPane()
    {
        _translationCts?.Cancel();
        _bilingualMode = false;
        TranslationView.Visibility = Visibility.Collapsed;
        PaneColumn.Width = new GridLength(0);
        TranslationView.Clear();
    }

    /// <summary>双语对照开关：打开后按当前页整页翻译（左原文右译文），再按一次关闭。</summary>
    public async Task ToggleBilingualAsync()
    {
        if (IsTranslationPaneOpen && _bilingualMode)
        {
            CloseTranslationPane();
            return;
        }

        _bilingualMode = true;
        _lastWasBilingual = true;
        OpenTranslationPane();
        TranslationView.SetEngine(_translation?.EngineLabelForSettings ?? "");
        await TranslateBilingualPageAsync();
    }

    private async Task TranslateBilingualPageAsync()
    {
        if (_translation is null)
        {
            return;
        }

        _bilingualMode = true;
        _lastWasBilingual = true;
        _lastWasOcr = false;
        OpenTranslationPane();
        TranslationView.SetEngine(_translation.EngineLabelForSettings);

        int page = ViewModel.CurrentPage;
        string source = ViewModel.GetPageText(page);

        if (string.IsNullOrWhiteSpace(source))
        {
            TranslationView.BeginBilingual("", $"本页无文字层，先识别第 {page + 1} 页…");
            try
            {
                OcrPageText ocr = await ViewModel.RecognizePageAsync(page, CancellationToken.None);
                source = ocr.Text;
            }
            catch (Exception ex)
            {
                App.Log("bilingual ocr failed: " + ex);
                TranslationView.ShowError("识别失败：" + ex.Message, "");
                return;
            }

            if (string.IsNullOrWhiteSpace(source))
            {
                TranslationView.ShowError("本页没有可翻译的文字。", "");
                return;
            }
        }

        _translationCts?.Cancel();
        _translationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _translationCts = cts;

        TranslationView.BeginBilingual(source, $"翻译第 {page + 1} 页…");

        try
        {
            IReadOnlyList<string> chunks = PageTextChunker.Chunk(source, out bool truncated);
            var progress = new Progress<int>(done =>
                TranslationView.ShowStatus($"翻译中… {done}/{chunks.Count} 段"));
            TranslationAttempt attempt = await _translation.TranslateChunksAsync(chunks, progress, cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (attempt.RouteError is { } routeError)
            {
                await HandleRouteErrorAsync(routeError, "");
                return;
            }

            TranslateResult result = attempt.Result!;
            if (!result.Ok)
            {
                TranslationView.ShowError(result.Error ?? "翻译失败。", "");
                return;
            }

            TranslationView.ShowBilingual(result.Text, result);
            if (truncated)
            {
                TranslationView.ShowStatus("原文超过单次上限，已截断后翻译。");
            }
        }
        catch (OperationCanceledException)
        {
            // 换页/关标签/新请求
        }
        catch (Exception ex)
        {
            App.Log("bilingual translate failed: " + ex);
            TranslationView.ShowError("翻译失败：" + ex.Message, "");
        }
    }

    /// <summary>翻译选中文本；没有选区时退化为翻译本页。</summary>
    public Task TranslateSelectionAsync()
    {
        string source = CanvasHost.GetSelectionText();
        return string.IsNullOrWhiteSpace(source)
            ? TranslatePageAsync()
            : TranslateAsync(source, fromPage: false);
    }

    /// <summary>翻译当前页：有文字层直接翻；扫描页先识别再翻（同一按钮不要求用户先点识别）。</summary>
    public async Task TranslatePageAsync()
    {
        string pageText = ViewModel.GetPageText(ViewModel.CurrentPage);
        if (!string.IsNullOrWhiteSpace(pageText))
        {
            _lastWasOcr = false;
            await TranslateAsync(pageText, fromPage: true);
            return;
        }

        OpenTranslationPane();
        TranslationView.SetEngine(ViewModel.OcrEngineLabel);

        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        var cts = new CancellationTokenSource();
        _ocrCts = cts;

        TranslationView.BeginBusy("", $"本页无文字层，先识别第 {ViewModel.CurrentPage + 1} 页…");
        try
        {
            OcrPageText page = await ViewModel.RecognizePageAsync(ViewModel.CurrentPage, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (page.IsEmpty)
            {
                TranslationView.ShowOcr(page, ViewModel.OcrEngineLabel);
                return;
            }

            _lastWasOcr = false;
            await TranslateAsync(page.Text, fromPage: true);
        }
        catch (OperationCanceledException)
        {
            // 关标签/重新识别
        }
        catch (Exception ex)
        {
            App.Log("ocr before translate failed: " + ex);
            TranslationView.ShowError("识别失败：" + ex.Message, "");
        }
    }

    /// <summary>识别当前页（扫描件）并在译文栏展示可复制的文本。</summary>
    public async Task RecognizePageAsync()
    {
        _lastWasOcr = true;
        OpenTranslationPane();
        TranslationView.SetEngine(ViewModel.OcrEngineLabel);

        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        var cts = new CancellationTokenSource();
        _ocrCts = cts;

        TranslationView.BeginBusy("", $"识别第 {ViewModel.CurrentPage + 1} 页…");
        try
        {
            OcrPageText page = await ViewModel.RecognizePageAsync(ViewModel.CurrentPage, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            TranslationView.ShowOcr(page, ViewModel.OcrEngineLabel);
        }
        catch (OperationCanceledException)
        {
            // 关标签/再次识别
        }
        catch (Exception ex)
        {
            App.Log("ocr failed: " + ex);
            TranslationView.ShowError("识别失败：" + ex.Message, "");
        }
    }

    private void OnOcrStatus(string status)
    {
        if (IsTranslationPaneOpen)
        {
            TranslationView.ShowStatus(status);
        }
    }

    private void OnOcrProgress(int done, int total)
    {
        if (done < 0)
        {
            TranslationView.EndBusy();
            return;
        }

        TranslationView.ShowStatus($"识别中 {done}/{total} 页…");
    }

    /// <summary>识别全文（扫描件建文字层并纳入搜索），进度显示在译文栏与状态栏。</summary>
    public async Task RecognizeDocumentAsync()
    {
        _lastWasOcr = true;
        OpenTranslationPane();
        TranslationView.SetEngine(ViewModel.OcrEngineLabel);
        TranslationView.BeginBusy("", "准备识别全文…");

        try
        {
            await ViewModel.StartDocumentOcrAsync();
            if (ViewModel.OcrCachedPageCount == 0)
            {
                TranslationView.ShowError("没有可识别的页（可能每页都已有文字层）。", "");
            }
            else
            {
                TranslationView.EndBusy();
                TranslationView.ShowStatus($"识别完成：已缓存 {ViewModel.OcrCachedPageCount} 页，Ctrl+F 可搜索扫描页文字。");
            }
        }
        catch (OperationCanceledException)
        {
            TranslationView.EndBusy();
        }
        catch (Exception ex)
        {
            App.Log("document ocr failed: " + ex);
            TranslationView.ShowError("识别失败：" + ex.Message, "");
        }
    }

    private async Task RetryTranslationAsync()
    {
        if (_lastWasBilingual)
        {
            await TranslateBilingualPageAsync();
            return;
        }

        if (_lastWasOcr)
        {
            await RecognizePageAsync();
            return;
        }

        if (string.IsNullOrEmpty(_lastTranslationSource))
        {
            return;
        }

        await TranslateAsync(_lastTranslationSource, _lastTranslationFromPage);
    }

    private async Task TranslateAsync(string source, bool fromPage)
    {
        if (_translation is null)
        {
            return;
        }

        _lastTranslationSource = source;
        _lastTranslationFromPage = fromPage;
        _lastWasOcr = false;
        _lastWasBilingual = false;
        _bilingualMode = false;
        OpenTranslationPane();
        TranslationView.SetEngine(_translation.EngineLabelForSettings);

        _translationCts?.Cancel();
        _translationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _translationCts = cts;

        string displaySource = source.Length > 4000 ? source[..4000] + "…" : source;
        TranslationView.BeginBusy(displaySource, fromPage ? $"翻译第 {ViewModel.CurrentPage + 1} 页…" : "翻译中…");

        try
        {
            TranslationAttempt attempt;
            bool inputTruncated;

            if (fromPage && source.Length > TranslateClient.MaxInputChars)
            {
                IReadOnlyList<string> chunks = PageTextChunker.Chunk(source, out inputTruncated);
                var progress = new Progress<int>(done =>
                    TranslationView.ShowStatus($"翻译中… {done}/{chunks.Count} 段"));
                attempt = await _translation.TranslateChunksAsync(chunks, progress, cts.Token);
            }
            else
            {
                string limited = TranslateClient.LimitInput(source, out inputTruncated);
                attempt = await _translation.TranslateAsync(limited, cts.Token);
            }

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (attempt.RouteError is { } routeError)
            {
                await HandleRouteErrorAsync(routeError, displaySource);
                return;
            }

            TranslateResult result = attempt.Result!;
            if (!result.Ok)
            {
                TranslationView.ShowError(result.Error ?? "翻译失败。", displaySource);
                return;
            }

            TranslationView.ShowResult(result, displaySource);
            if (inputTruncated)
            {
                TranslationView.ShowStatus("原文超过单次上限，已截断后翻译。");
            }
        }
        catch (OperationCanceledException)
        {
            // 换页/关标签/新请求取代旧请求
        }
        catch (Exception ex)
        {
            App.Log("translate failed: " + ex);
            TranslationView.ShowError("翻译失败：" + ex.Message, displaySource);
        }
    }

    private async Task HandleRouteErrorAsync(TranslationRouteError error, string source)
    {
        switch (error.Code)
        {
            case TranslationRouteError.CloudConsentMissing:
                if (await ConfirmCloudConsentAsync())
                {
                    _translation!.SetConsent(true);
                    await RetryTranslationAsync();
                    return;
                }

                TranslationView.ShowError("未同意联网翻译，已取消。", source);
                return;

            case TranslationRouteError.CloudNotConfigured:
            case TranslationRouteError.EndpointInvalid:
            case TranslationRouteError.OfflinePackMissing:
                SettingsRequested?.Invoke();
                TranslationView.ShowError(error.Message + "（配置完成后点「重试」）", source);
                return;

            default:
                TranslationView.ShowError(error.Message, source);
                return;
        }
    }

    private async Task<bool> ConfirmCloudConsentAsync()
    {
        if (XamlRoot is null)
        {
            return false;
        }

        string host = TranslateClient.DisplayHost(_translation?.CurrentSettings().BaseUrl);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "把文字发送到云端翻译？",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "翻译时只发送你选中的文字（或当前页的文字层），不会上传 PDF、图片或文件名。\n\n" +
                       $"目标端点：{host}（可在「翻译与识别」设置里改成本机地址）。\n\n" +
                       "API Key 使用 Windows 账户加密后保存在本机，不会明文落盘。",
            },
            PrimaryButtonText = "同意并继续",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.F3:
            {
                bool shift = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
                MoveSearch(shift ? -1 : 1);
                e.Handled = true;
                return;
            }

            case VirtualKey.Down:
                MoveSearch(1);
                e.Handled = true;
                return;

            case VirtualKey.Up:
                MoveSearch(-1);
                e.Handled = true;
                return;

            case VirtualKey.Escape:
                CloseSearch();
                e.Handled = true;
                return;

            case VirtualKey.Enter:
                e.Handled = true;
                // 输入没变就走「下一处」，改过关键字才重新全文搜索。
                if (_lastQuery == SearchBox.Text.Trim() && ViewModel.SearchHits.Count > 0)
                {
                    MoveSearch(1);
                }
                else
                {
                    await RunSearchAsync();
                }

                return;
        }
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        await RunSearchAsync();
    }

    private async void OnSearchOptionClick(object sender, RoutedEventArgs e)
    {
        // 选项变了就按新条件重搜；没输入时只记住开关状态。
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            await RunSearchAsync();
        }
    }

    private async Task RunSearchAsync()
    {
        string query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            ClearSearchState();
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;

        _lastQuery = query;
        _lastProgressTick = 0;
        SearchStatus.Text = "搜索中…";
        ResultsPanel.Visibility = Visibility.Collapsed;

        var progress = new Progress<SearchProgress>(p =>
        {
            long now = Environment.TickCount64;
            if (now - _lastProgressTick < 180)
            {
                return;
            }

            _lastProgressTick = now;
            SearchStatus.Text = $"搜索中… {p.PagesScanned}/{p.PageCount} 页 · {p.HitCount} 处";
        });

        try
        {
            SearchResultSet result = await ViewModel.SearchAsync(
                new SearchOptions(query, CaseToggle.IsChecked == true, WordToggle.IsChecked == true),
                progress,
                token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            ViewModel.SetSearchResults(result.Hits, result.Truncated);
            ResultsPanel.Visibility = result.Hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SelectResult(ViewModel.CurrentHitIndex);
            UpdateSearchStatus();

            if (result.Hits.Count > 0)
            {
                ScrollToHit(result.Hits[0]);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer search.
        }
        catch (Exception ex)
        {
            SearchStatus.Text = $"搜索失败：{ex.Message}";
        }
    }

    private void UpdateSearchStatus()
    {
        int count = ViewModel.SearchHits.Count;
        if (count == 0)
        {
            SearchStatus.Text = "无结果";
            return;
        }

        SearchHit? hit = ViewModel.CurrentHit;
        string text = $"{ViewModel.CurrentHitIndex + 1}/{count} · 第 {(hit?.PageIndex ?? 0) + 1} 页";
        if (ViewModel.SearchTruncated)
        {
            text += "（结果已截断）";
        }

        SearchStatus.Text = text;
    }

    private void SelectResult(int index)
    {
        _suppressResultSelection = true;
        ResultList.SelectedIndex = index;
        _suppressResultSelection = false;
        if (index >= 0 && index < ResultList.Items.Count)
        {
            ResultList.ScrollIntoView(ResultList.Items[index]);
        }
    }

    private void OnResultSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressResultSelection || ResultList.SelectedIndex < 0)
        {
            return;
        }

        // 点击结果行：直接激活该命中（滚动到命中行由 SearchHitActivated 触发）。
        if (ViewModel.MoveSearchTo(ResultList.SelectedIndex) is not null)
        {
            UpdateSearchStatus();
        }
    }

    private void OnPrevClick(object sender, RoutedEventArgs e) => MoveSearch(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => MoveSearch(1);

    private void OnCloseSearchClick(object sender, RoutedEventArgs e) => CloseSearch();

    private void CloseSearch()
    {
        SearchBar.Visibility = Visibility.Collapsed;
        ClearSearchState();
    }

    private void ClearSearchState()
    {
        _searchCts?.Cancel();
        ViewModel.ClearSearch();
        ResultsPanel.Visibility = Visibility.Collapsed;
        SearchStatus.Text = string.Empty;
        _lastQuery = null;
        SelectResult(-1);
    }
}
