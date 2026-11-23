using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfDesk.App.ViewModels;
using Windows.System;

namespace PdfDesk.App.Views;

public sealed partial class PdfTabView : UserControl
{
    private CancellationTokenSource? _searchCts;
    private string? _lastQuery;
    private bool _suppressResultSelection;
    private long _lastProgressTick;

    public PdfTabView(DocumentTabViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        CanvasHost.SetViewModel(viewModel);
        CanvasHost.SetDark(viewModel.DarkReading);
        CanvasHost.ViewStateChanged += () => ViewStateChanged?.Invoke();
        viewModel.SearchHitActivated += OnSearchHitActivated;
        ResultList.ItemsSource = viewModel.SearchResults;
    }

    public event Action? ViewStateChanged;

    public DocumentTabViewModel ViewModel { get; }

    /// <summary>
    /// Detaches from the document before the view-model is disposed: native text
    /// pages and GPU bitmaps must be released while the PDFium document is alive.
    /// </summary>
    public void Close()
    {
        ViewModel.SearchHitActivated -= OnSearchHitActivated;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        CanvasHost.Close();
    }

    private void OnSearchHitActivated(SearchHit hit)
    {
        ScrollToHit(hit);
    }

    /// <summary>Jumps to a hit and lands the matched line in view instead of the page top.</summary>
    private void ScrollToHit(SearchHit hit)
    {
        double offset = ViewModel.GetCharOffsetInPage(hit.PageIndex, hit.CharIndex);
        CanvasHost.ScrollToPage(hit.PageIndex, offset);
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

    public double CurrentZoom => ViewModel.Zoom;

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
