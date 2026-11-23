using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfDesk.App.ViewModels;
using Windows.System;

namespace PdfDesk.App.Views;

public sealed partial class PdfTabView : UserControl
{
    private CancellationTokenSource? _searchCts;

    public PdfTabView(DocumentTabViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        CanvasHost.SetViewModel(viewModel);
        CanvasHost.SetDark(viewModel.DarkReading);
        CanvasHost.ViewStateChanged += () => ViewStateChanged?.Invoke();
        viewModel.SearchHitActivated += OnSearchHitActivated;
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

        ScrollToHit(hit);
        SearchStatus.Text = $"{ViewModel.CurrentHitIndex + 1}/{ViewModel.SearchHits.Count} · 第 {hit.PageIndex + 1} 页";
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

    public void SetDark(bool dark) => CanvasHost.SetDark(dark);

    public double CurrentZoom => ViewModel.Zoom;

    private async void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F3)
        {
            bool shift = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
            MoveSearch(shift ? -1 : 1);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            SearchBar.Visibility = Visibility.Collapsed;
            ViewModel.ClearSearch();
            e.Handled = true;
            return;
        }

        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        await RunSearchAsync();
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        await RunSearchAsync();
    }

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;
        SearchStatus.Text = "搜索中…";

        try
        {
            IReadOnlyList<SearchHit> hits = await ViewModel.SearchAsync(SearchBox.Text, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            ViewModel.SetSearchResults(hits);
            if (hits.Count == 0)
            {
                SearchStatus.Text = "无结果";
                return;
            }

            SearchStatus.Text = $"{ViewModel.CurrentHitIndex + 1}/{hits.Count} · 第 {hits[0].PageIndex + 1} 页";
            ScrollToHit(hits[0]);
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

    private void OnPrevClick(object sender, RoutedEventArgs e) => MoveSearch(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => MoveSearch(1);

    private void OnCloseSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBar.Visibility = Visibility.Collapsed;
        ViewModel.ClearSearch();
    }
}
