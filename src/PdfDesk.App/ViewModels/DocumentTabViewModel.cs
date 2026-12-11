using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfDesk.Ml.Ocr;
using PdfDesk.Ocr;
using PdfDesk.Pdf;
using PdfDesk.Rendering;
using PdfDesk.Storage;

namespace PdfDesk.App.ViewModels;

public readonly record struct HighlightRect(double X, double Y, double Width, double Height, bool IsCurrent)
{
    public static HighlightRect FromBox(PdfCharBox box, PdfPageInfo page, int userRotation, double unitsPerPoint, bool current)
    {
        int rotation = page.TotalRotation(userRotation);
        (double x1, double y1) = PageTransform.PageToView(box.Left, box.Bottom, page.RawWidthPoints, page.RawHeightPoints, rotation, unitsPerPoint);
        (double x2, double y2) = PageTransform.PageToView(box.Right, box.Top, page.RawWidthPoints, page.RawHeightPoints, rotation, unitsPerPoint);

        return new HighlightRect(
            Math.Min(x1, x2),
            Math.Min(y1, y2),
            Math.Abs(x2 - x1),
            Math.Abs(y2 - y1),
            current);
    }
}

public enum SearchSource
{
    /// <summary>PDF 文字层</summary>
    Text,

    /// <summary>扫描页的 OCR 结果</summary>
    Ocr,
}

public sealed record SearchHit(
    int PageIndex,
    int CharIndex,
    int CharCount,
    string Snippet,
    SearchSource Source = SearchSource.Text,
    int OcrLineIndex = -1)
{
    public string PageText => $"第 {PageIndex + 1} 页";
}

public readonly record struct SearchOptions(string Query, bool MatchCase, bool WholeWord);

public readonly record struct SearchProgress(int PagesScanned, int PageCount, int HitCount);

public sealed record SearchResultSet(IReadOnlyList<SearchHit> Hits, int PagesScanned, bool Truncated);

public sealed partial class DocumentTabViewModel : ObservableObject, IDisposable
{
    private const int MaxRejectedTiles = 4096;
    private const int MaxCachedThumbnails = 400;
    /// <summary>结果上限，防止在超大文档里搜单个字符时撑爆列表。</summary>
    private const int MaxSearchHits = 5000;
    private const int MaxMatchesPerPage = 200;
    // 页信息分块读取：首批小一点让首屏尽快出来，之后按低优先级块补完。
    private const int InitialPageInfoBatch = 160;
    private const int PageInfoBatch = 128;
    private const int PageInfoLayoutRefresh = 512;

    private readonly string _path;
    private readonly string? _password;
    private readonly AppStateStore _store;
    private readonly DispatcherQueue _dispatcher;
    private readonly HashSet<TileKey> _pending = new();
    private readonly HashSet<TileKey> _rejected = new();
    private readonly object _pendingGate = new();
    private readonly BlockingCollection<(int PageIndex, int Rotation, int TargetPixels, Action<ImageSource> Ready)> _thumbnailQueue = new();
    private readonly CancellationTokenSource _thumbnailCts = new();
    private readonly Dictionary<(int Page, int Rotation), ImageSource> _thumbCache = new();
    private readonly Queue<(int Page, int Rotation)> _thumbOrder = new();
    private readonly Dictionary<int, (int Version, double UnitsPerPoint, List<HighlightRect> Rects)> _highlightCache = new();
    private readonly object _thumbnailGate = new();
    private readonly List<SearchHit> _searchHits = new();
    private readonly System.Diagnostics.Stopwatch _pageInfoStopwatch = new();

    private Thread? _thumbnailThread;
    private int _searchVersion;
    private int _currentHitIndex = -1;
    private int _pageInfosAtLastLayoutRefresh;
    private double _maxPageDimensionPoints;
    private bool _disposed;

    private DocumentTabViewModel(
        string path,
        string? password,
        AppStateStore store,
        ReadingPosition? position,
        PdfDocument document)
    {
        _path = path;
        _password = password;
        _store = store;
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("DocumentTabViewModel must be created on the UI thread.");

        Document = document;
        Title = Document.Metadata.Title ?? Path.GetFileNameWithoutExtension(path);
        _maxPageDimensionPoints = Document.Pages.Count == 0
            ? 612
            : Document.Pages.Max(p => Math.Max(p.RawWidthPoints, p.RawHeightPoints));

        Zoom = ZoomMath.Clamp(position?.Zoom ?? 1.0);
        UserRotation = (position?.Rotation ?? 0) & 3;
        Layout = new PageLayoutEngine(Document.Pages);
        Layout.Configure(Zoom, UserRotation);

        long cacheBytes = Math.Clamp(store.Settings.TileCacheMegabytes, 32, 512) * 1024L * 1024L;
        Cache = new TileCache(cacheBytes);
        // A single render thread avoids races in PDFium's system-font fallback,
        // which produced blank non-embedded CJK pages with concurrent workers.
        Scheduler = new RenderScheduler(path, Cache, workerCount: 1, password: password);
        Scheduler.TileReady += OnTileReady;
        Scheduler.TileFailed += OnTileFailed;
        Scheduler.TileDropped += OnTileDropped;
        Scheduler.WorkerFailed += OnWorkerFailed;
        App.Log("render scheduler started");

        RestorePosition = position;
    }

    /// <summary>
    /// Opens the document header plus the first page batch, then resolves the remaining
    /// page boxes on low-priority dispatcher turns. Large documents become interactive
    /// immediately instead of freezing the UI for the whole page-info scan.
    /// </summary>
    public static DocumentTabViewModel OpenIncremental(
        string path,
        string? password,
        AppStateStore store,
        ReadingPosition? position = null)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        PdfDocument document = PdfDocument.OpenLazy(path, password);
        App.Log($"document header opened in {stopwatch.ElapsedMilliseconds} ms, pages={document.PageCount}");

        DocumentTabViewModel model;
        try
        {
            model = new DocumentTabViewModel(path, password, store, position, document);
        }
        catch
        {
            document.Dispose();
            throw;
        }

        model.LoadInitialPageInfos();
        model.QueueNextPageInfoBatch();
        return model;
    }

    private void LoadInitialPageInfos()
    {
        _pageInfoStopwatch.Restart();
        Document.LoadPageInfos(InitialPageInfoBatch);
        RefreshLayoutForPageInfos();
        App.Log($"page infos first batch {Document.LoadedPageInfoCount}/{PageCount} in {_pageInfoStopwatch.ElapsedMilliseconds} ms");
    }

    private void QueueNextPageInfoBatch()
    {
        if (_disposed || Document.PageInfosComplete)
        {
            return;
        }

        // Low priority: input and rendering always win over page bookkeeping.
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, LoadNextPageInfoBatch);
    }

    private void LoadNextPageInfoBatch()
    {
        if (_disposed)
        {
            return;
        }

        if (Document.PageInfosComplete)
        {
            CompletePageInfoLoading();
            return;
        }

        int loaded = Document.LoadPageInfos(PageInfoBatch);
        if (loaded == 0 || Document.PageInfosComplete)
        {
            CompletePageInfoLoading();
            return;
        }

        if (Document.LoadedPageInfoCount - _pageInfosAtLastLayoutRefresh >= PageInfoLayoutRefresh)
        {
            RefreshLayoutForPageInfos();
        }

        PageInfoProgressChanged?.Invoke();
        QueueNextPageInfoBatch();
    }

    private void CompletePageInfoLoading()
    {
        RefreshLayoutForPageInfos();
        App.Log($"page infos loaded {Document.LoadedPageInfoCount}/{PageCount} in {_pageInfoStopwatch.ElapsedMilliseconds} ms");
    }

    private void RefreshLayoutForPageInfos()
    {
        _pageInfosAtLastLayoutRefresh = Document.LoadedPageInfoCount;
        if (Document.Pages.Count > 0)
        {
            _maxPageDimensionPoints = Document.Pages.Max(p => Math.Max(p.RawWidthPoints, p.RawHeightPoints));
        }

        Layout.Refresh();
        LayoutChanged?.Invoke();
        PageInfoProgressChanged?.Invoke();
    }

    public PdfDocument Document { get; }

    public PageLayoutEngine Layout { get; }

    public TileCache Cache { get; }

    public RenderScheduler Scheduler { get; }

    public ReadingPosition? RestorePosition { get; }

    public string FilePath => _path;

    public string Title { get; }

    public int PageCount => Document.PageCount;

    /// <summary>False while the page boxes are still being read in the background.</summary>
    public bool PageInfosComplete => Document.PageInfosComplete;

    public int LoadedPageInfoCount => Document.LoadedPageInfoCount;

    public double Zoom { get; private set; }

    public int UserRotation { get; private set; }

    public int CurrentPage { get; private set; }

    public bool DarkReading { get; set; }

    public string? Password => _password;

    public IReadOnlyList<SearchHit> SearchHits => _searchHits;

    /// <summary>Bound directly by the search result list.</summary>
    public ObservableCollection<SearchHit> SearchResults { get; } = new();

    public bool SearchTruncated { get; private set; }

    public int CurrentHitIndex => _currentHitIndex;

    public event Action? RepaintRequested;

    public event Action? LayoutChanged;

    /// <summary>Raised while page boxes are still being read in the background.</summary>
    public event Action? PageInfoProgressChanged;

    public event Action<SearchHit>? SearchHitActivated;

    public void UpdateViewport(
        double offset,
        double viewportWidthDip,
        double viewportHeightDip,
        double dpi,
        double horizontalOffset = 0,
        double horizontalCenterPad = 0)
    {
        if (_disposed || viewportHeightDip <= 0 || viewportWidthDip <= 0)
        {
            return;
        }

        int bucket = GetScaleBucket(dpi);
        double units = Layout.UnitsPerPoint;
        if (units <= 0)
        {
            return;
        }

        (int first, int last) = Layout.GetVisibleRange(offset, viewportHeightDip);
        if (first < 0)
        {
            return;
        }

        int generation = Scheduler.Generation;
        int prefetchFirst = Math.Max(0, first - 1);
        int prefetchLast = Math.Min(PageCount - 1, last + 1);
        for (int pageIndex = prefetchFirst; pageIndex <= prefetchLast; pageIndex++)
        {
            PdfPageInfo info = Document.Pages[pageIndex];
            PageRect rect = Layout.GetPageRect(pageIndex);
            int rotation = info.TotalRotation(UserRotation);
            (double rotatedWidth, double rotatedHeight) = PageTransform.RotatedSize(
                info.WidthPoints,
                info.HeightPoints,
                UserRotation);

            TileGrid grid = TileGrid.For(rotatedWidth, rotatedHeight, bucket, units);
            double dipPerTile = grid.DipPerTile;
            int startColumn = 0;
            int endColumn = grid.Columns - 1;
            if (rect.Width > viewportWidthDip)
            {
                double pageLeftInView = rect.Left - horizontalOffset + horizontalCenterPad;
                double xStart = Math.Max(0, -pageLeftInView);
                double xEnd = Math.Max(0, viewportWidthDip - pageLeftInView);
                startColumn = Math.Clamp((int)Math.Floor(xStart / dipPerTile), 0, grid.Columns - 1);
                endColumn = Math.Clamp((int)Math.Floor(xEnd / dipPerTile), 0, grid.Columns - 1);
            }

            bool visible = pageIndex >= first && pageIndex <= last;
            // 低清整页对可见页和相邻页都要备好：滚到下一页的瞬间就有内容，
            // 而不是先看见一个白页、等几百毫秒才慢慢长出字来。
            EnsurePlaceholder(pageIndex);

            double viewportBottom = offset + viewportHeightDip;
            if (visible)
            {
                RequestRows(pageIndex, rotation, grid.Rows, startColumn, endColumn, rect, offset, viewportBottom, dipPerTile, RenderPriority.VisibleTile, bucket, generation);

                // 视口上下各多半屏：继续滚时瓦片已经在了，翻页才接得上。
                double aheadTop = offset - viewportHeightDip * 0.5;
                double aheadBottom = viewportBottom + viewportHeightDip * 0.5;
                RequestRows(pageIndex, rotation, grid.Rows, startColumn, endColumn, rect, aheadTop, aheadBottom, dipPerTile, RenderPriority.VisiblePageRemainder, bucket, generation);
                continue;
            }

            // 相邻页只预取靠视口那一屏，避免把整个下一页都排进单线程队列。
            double bandTop = pageIndex < first ? rect.Bottom - viewportHeightDip : rect.Top;
            double bandBottom = pageIndex < first ? rect.Bottom : rect.Top + viewportHeightDip;
            RequestRows(pageIndex, rotation, grid.Rows, startColumn, endColumn, rect, bandTop, bandBottom, dipPerTile, RenderPriority.AdjacentPage, bucket, generation);
        }
    }

    private void RequestRows(
        int pageIndex,
        int rotation,
        int rows,
        int startColumn,
        int endColumn,
        PageRect rect,
        double bandTopDoc,
        double bandBottomDoc,
        double dipPerTile,
        int priority,
        int bucket,
        int generation)
    {
        double fromPageTop = Math.Max(0, bandTopDoc - rect.Top);
        double toPageBottom = Math.Min(rect.Height, bandBottomDoc - rect.Top);
        if (toPageBottom <= 0 || fromPageTop >= rect.Height)
        {
            return;
        }

        int startRow = Math.Clamp((int)Math.Floor(fromPageTop / dipPerTile), 0, rows - 1);
        int endRow = Math.Clamp((int)Math.Floor(toPageBottom / dipPerTile), 0, rows - 1);

        for (int row = startRow; row <= endRow; row++)
        {
            for (int column = startColumn; column <= endColumn; column++)
            {
                var key = new TileKey(pageIndex, bucket, rotation, column, row);
                if (Cache.Contains(key))
                {
                    continue;
                }

                lock (_pendingGate)
                {
                    // 不可渲染的 key 不再重排，否则滚轮/滚动每次唤醒都会重试同一张死瓦片。
                    if (_rejected.Contains(key) || !_pending.Add(key))
                    {
                        continue;
                    }
                }

                Scheduler.Enqueue(new TileRequest(key, UserRotation, priority, generation));
            }
        }
    }

    public TilePixels? TryGetTile(TileKey key)
    {
        return Cache.TryGet(key, out TilePixels pixels) ? pixels : null;
    }

    public int GetScaleBucket(double dpi)
    {
        int bucket = ZoomMath.ScaleBucket(Zoom * dpi / 72.0);
        // 与 TileRenderer 共用同一个单边像素上限，超出时压低档位而不是让渲染失败。
        int cap = (int)Math.Floor(
            TileRenderer.MaxRenderPixelsPerSide * (double)ZoomMath.BucketUnitsPerScale / Math.Max(1.0, _maxPageDimensionPoints));
        return Math.Clamp(bucket, 1, Math.Max(1, Math.Min(ZoomMath.MaxScaleBucket, cap)));
    }

    /// <summary>
    /// Key of the whole-page low-resolution stand-in: a 1×1 tile grid whose scale
    /// fits the rotated page inside a single 512² tile. Independent of zoom, so it
    /// survives zoom changes and is only rebuilt when the rotation changes.
    /// </summary>
    private TileKey GetPlaceholderKey(int pageIndex)
    {
        PdfPageInfo info = Document.Pages[pageIndex];
        (double width, double height) = PageTransform.RotatedSize(
            info.WidthPoints,
            info.HeightPoints,
            UserRotation);
        double longest = Math.Max(1.0, Math.Max(width, height));
        int rotation = info.TotalRotation(UserRotation);
        int bucket = ZoomMath.ScaleBucket(TileRenderer.TileSize / longest);
        return new TileKey(pageIndex, bucket, rotation, 0, 0);
    }

    public void EnsurePlaceholder(int pageIndex)
    {
        if (_disposed || (uint)pageIndex >= (uint)PageCount)
        {
            return;
        }

        TileKey key = GetPlaceholderKey(pageIndex);
        if (Cache.Contains(key))
        {
            return;
        }

        lock (_pendingGate)
        {
            if (_rejected.Contains(key) || !_pending.Add(key))
            {
                return;
            }
        }

        Scheduler.Enqueue(new TileRequest(key, UserRotation, RenderPriority.Placeholder, Scheduler.Generation));
    }

    /// <summary>Cached low-resolution page image for the current rotation, if already rendered.</summary>
    public TilePixels? TryGetPlaceholder(int pageIndex, out int rotationQuarter)
    {
        rotationQuarter = 0;
        if (_disposed || (uint)pageIndex >= (uint)PageCount)
        {
            return null;
        }

        TileKey key = GetPlaceholderKey(pageIndex);
        rotationQuarter = key.RotationQuarter;
        return Cache.TryGet(key, out TilePixels pixels) ? pixels : null;
    }

    /// <summary>Vertical offset (DIP, from the page top) of a character, used to land search hits on the right line.</summary>
    public double GetCharOffsetInPage(int pageIndex, int charIndex)
    {
        if (_disposed || (uint)pageIndex >= (uint)PageCount)
        {
            return 0;
        }

        try
        {
            using PdfTextPage textPage = Document.CreateTextPage(pageIndex);
            if (textPage.CharCount == 0)
            {
                return 0;
            }

            PdfCharBox box = textPage.GetCharBox(Math.Clamp(charIndex, 0, textPage.CharCount - 1));
            if (box.IsEmpty)
            {
                return 0;
            }

            PdfPageInfo info = Document.Pages[pageIndex];
            int rotation = info.TotalRotation(UserRotation);
            (_, double y) = PageTransform.PageToView(
                box.Left,
                box.Top,
                info.RawWidthPoints,
                info.RawHeightPoints,
                rotation,
                Layout.UnitsPerPoint);
            return y;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>OCR 命中行在页面内的纵向偏移（DIP，从页顶算），用于滚动到扫描件命中行。</summary>
    public double GetOcrLineOffsetInPage(int pageIndex, int lineIndex)
    {
        HighlightRect? rect = GetOcrLineHighlight(pageIndex, lineIndex);
        return rect?.Y ?? 0;
    }

    /// <summary>OCR 命中行的画布高亮矩形（用户空间 → 视图坐标，与文本高亮同一套变换）。</summary>
    public HighlightRect? GetOcrLineHighlight(int pageIndex, int lineIndex)
    {
        if (_disposed || (uint)pageIndex >= (uint)PageCount || _ocrStore is null)
        {
            return null;
        }

        if (!_ocrStore.TryGet(pageIndex, out OcrPageText? page) || page is null
            || (uint)lineIndex >= (uint)page.Lines.Count)
        {
            return null;
        }

        try
        {
            OcrLine line = page.Lines[lineIndex];
            PdfPageInfo info = Document.Pages[pageIndex];
            int rotation = info.TotalRotation(UserRotation);

            (double x1, double y1) = PageTransform.PageToView(
                line.Left, line.Bottom, info.RawWidthPoints, info.RawHeightPoints, rotation, Layout.UnitsPerPoint);
            (double x2, double y2) = PageTransform.PageToView(
                line.Right, line.Top, info.RawWidthPoints, info.RawHeightPoints, rotation, Layout.UnitsPerPoint);

            return new HighlightRect(
                Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1), true);
        }
        catch
        {
            return null;
        }
    }

    public void SetZoom(double zoom)
    {
        zoom = ZoomMath.Clamp(zoom);
        if (Math.Abs(zoom - Zoom) < 0.001)
        {
            return;
        }

        Zoom = zoom;
        Layout.Configure(zoom, UserRotation);
        InvalidateTiles();
        LayoutChanged?.Invoke();
    }

    public void Rotate()
    {
        UserRotation = (UserRotation + 1) & 3;
        Layout.Configure(Zoom, UserRotation);
        // 缩略图按旋转后的版面渲染，缓存键含旋转角度，换角度后旧图直接作废。
        ClearThumbnailCache();
        InvalidateTiles();
        LayoutChanged?.Invoke();
    }

    public void SetCurrentPage(int pageIndex)
    {
        CurrentPage = Math.Clamp(pageIndex, 0, Math.Max(0, PageCount - 1));
    }

    /// <summary>
    /// 取一页的文字层文本（「翻译本页」用）。文本页按需创建并立即释放，
    /// 不在 UI 线程长期持有原生句柄；扫描页返回空串，调用方据此提示先识别。
    /// </summary>
    public string GetPageText(int pageIndex)
    {
        if (Document.PageCount == 0)
        {
            return string.Empty;
        }

        pageIndex = Math.Clamp(pageIndex, 0, Document.PageCount - 1);
        try
        {
            using PdfTextPage page = Document.CreateTextPage(pageIndex);
            return page.GetText();
        }
        catch (Exception ex)
        {
            App.Log("GetPageText failed: " + ex.Message);
            return string.Empty;
        }
    }

    public async Task<SearchResultSet> SearchAsync(        SearchOptions options,
        IProgress<SearchProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Query))
        {
            return new SearchResultSet([], 0, false);
        }

        // 搜索前确保 OCR 缓存已就绪：重启后即使没有先做识别，也能搜到上次落盘的扫描页文字。
        try
        {
            EnsureOcrStore();
        }
        catch (Exception ex)
        {
            App.Log("ocr store init failed: " + ex.Message);
        }

        OcrStore? ocrStore = _ocrStore;

        return await Task.Run(() =>
        {
            var results = new List<SearchHit>();
            int pagesScanned = 0;
            bool truncated = false;
            using PdfDocument document = PdfDocument.Open(_path, _password);
            for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pagesScanned = pageIndex + 1;
                using PdfTextPage textPage = document.CreateTextPage(pageIndex);
                foreach (PdfTextMatch match in textPage.Find(
                    options.Query,
                    options.MatchCase,
                    options.WholeWord,
                    MaxMatchesPerPage))
                {
                    int snippetCount = Math.Min(match.CharCount + 40, textPage.CharCount - match.CharIndex);
                    string snippet = textPage.GetText(match.CharIndex, Math.Max(0, snippetCount))
                        .Replace('\r', ' ')
                        .Replace('\n', ' ')
                        .Trim();
                    results.Add(new SearchHit(pageIndex, match.CharIndex, match.CharCount, snippet));
                    if (results.Count >= MaxSearchHits)
                    {
                        truncated = true;
                        break;
                    }
                }

                // 扫描页没有文字层：搜索缓存的 OCR 文本，命中行用于跳转/高亮。
                if (!truncated && textPage.CharCount == 0 && ocrStore is not null
                    && ocrStore.TryGet(pageIndex, out OcrPageText? ocrPage) && ocrPage is not null)
                {
                    foreach (OcrMatch match in OcrTextSearch.Find(
                        ocrPage, options.Query, options.MatchCase, options.WholeWord, MaxMatchesPerPage))
                    {
                        results.Add(new SearchHit(
                            pageIndex, match.Start, match.Count, match.Snippet,
                            SearchSource.Ocr, match.LineIndex));
                        if (results.Count >= MaxSearchHits)
                        {
                            truncated = true;
                            break;
                        }
                    }
                }

                if (truncated)
                {
                    break;
                }

                // 每页都报进度会把 UI 线程刷爆；按页数间隔节流，命中数变化时补报一次。
                if (progress is not null && (pagesScanned % 16 == 0 || pagesScanned == document.PageCount))
                {
                    progress.Report(new SearchProgress(pagesScanned, document.PageCount, results.Count));
                }
            }

            progress?.Report(new SearchProgress(pagesScanned, document.PageCount, results.Count));
            return new SearchResultSet(results, pagesScanned, truncated);
        }, cancellationToken);
    }

    public void SetSearchResults(IReadOnlyList<SearchHit> hits, bool truncated = false)
    {
        _searchHits.Clear();
        _searchHits.AddRange(hits);
        SearchResults.Clear();
        foreach (SearchHit hit in hits)
        {
            SearchResults.Add(hit);
        }

        SearchTruncated = truncated;
        _currentHitIndex = hits.Count > 0 ? 0 : -1;
        _searchVersion++;
        _highlightCache.Clear();
        RepaintRequested?.Invoke();
    }

    public void ClearSearch()
    {
        _searchHits.Clear();
        SearchResults.Clear();
        SearchTruncated = false;
        _currentHitIndex = -1;
        _searchVersion++;
        _highlightCache.Clear();
        RepaintRequested?.Invoke();
    }

    public SearchHit? MoveSearch(int direction)
    {
        if (_searchHits.Count == 0)
        {
            return null;
        }

        return MoveSearchTo((_currentHitIndex + direction + _searchHits.Count) % _searchHits.Count);
    }

    /// <summary>Activates a specific hit (result list click).</summary>
    public SearchHit? MoveSearchTo(int index)
    {
        if (index < 0 || index >= _searchHits.Count)
        {
            return null;
        }

        _currentHitIndex = index;
        _highlightCache.Clear();
        SearchHit hit = _searchHits[index];
        SearchHitActivated?.Invoke(hit);
        RepaintRequested?.Invoke();
        return hit;
    }

    public SearchHit? CurrentHit =>
        _currentHitIndex >= 0 && _currentHitIndex < _searchHits.Count ? _searchHits[_currentHitIndex] : null;

    public IReadOnlyList<HighlightRect> GetSearchHighlights(int pageIndex, double unitsPerPoint)
    {
        if (_highlightCache.TryGetValue(pageIndex, out var cached)
            && cached.Version == _searchVersion
            && Math.Abs(cached.UnitsPerPoint - unitsPerPoint) < 0.0001)
        {
            return cached.Rects;
        }

        var rects = new List<HighlightRect>();
        PdfPageInfo page = Document.Pages[pageIndex];
        using PdfTextPage? textPage = TryCreateTextPage(pageIndex);

        if (textPage is not null)
        {
            for (int hitIndex = 0; hitIndex < _searchHits.Count; hitIndex++)
            {
                SearchHit hit = _searchHits[hitIndex];
                if (hit.PageIndex != pageIndex)
                {
                    continue;
                }

                PdfCharBox box = Union(hit.CharIndex, hit.CharCount, textPage);
                if (!box.IsEmpty)
                {
                    rects.Add(HighlightRect.FromBox(box, page, UserRotation, unitsPerPoint, hitIndex == _currentHitIndex));
                }
            }
        }

        _highlightCache[pageIndex] = (_searchVersion, unitsPerPoint, rects);
        return rects;
    }

    public void RequestThumbnail(int pageIndex, int targetPixels, Action<ImageSource> onReady)
    {
        EnsureThumbnailThread();
        try
        {
            _thumbnailQueue.Add((pageIndex, UserRotation, Math.Clamp(targetPixels, 64, TileRenderer.TileSize), onReady));
        }
        catch (InvalidOperationException)
        {
            // Queue was completed during shutdown.
        }
    }

    /// <summary>
    /// Thumbnails already rendered for this document and rotation. Lets the side
    /// pane rebuild instantly on tab switches instead of re-rendering every page.
    /// </summary>
    public ImageSource? TryGetThumbnail(int pageIndex)
    {
        return _thumbCache.TryGetValue((pageIndex, UserRotation), out ImageSource? image) ? image : null;
    }

    private void CacheThumbnail(int pageIndex, int rotation, ImageSource image)
    {
        var key = (pageIndex, rotation);
        if (_thumbCache.ContainsKey(key))
        {
            return;
        }

        _thumbCache[key] = image;
        _thumbOrder.Enqueue(key);
        while (_thumbOrder.Count > MaxCachedThumbnails)
        {
            _thumbCache.Remove(_thumbOrder.Dequeue());
        }
    }

    private void ClearThumbnailCache()
    {
        _thumbCache.Clear();
        _thumbOrder.Clear();
    }

    public void SavePosition(double scrollOffset)
    {
        var position = new ReadingPosition
        {
            Zoom = Zoom,
            Rotation = UserRotation,
            PageIndex = CurrentPage,
            ScrollOffset = scrollOffset,
        };
        _store.SetPosition(_path, position);
    }

    private PdfTextPage? TryCreateTextPage(int pageIndex)
    {
        try
        {
            return Document.CreateTextPage(pageIndex);
        }
        catch
        {
            return null;
        }
    }

    private static PdfCharBox Union(int start, int count, PdfTextPage textPage)
    {
        double left = double.MaxValue;
        double bottom = double.MaxValue;
        double right = double.MinValue;
        double top = double.MinValue;
        bool any = false;

        for (int i = start; i < start + count && i < textPage.CharCount; i++)
        {
            PdfCharBox box = textPage.GetCharBox(i);
            if (box.IsEmpty)
            {
                continue;
            }

            any = true;
            left = Math.Min(left, box.Left);
            bottom = Math.Min(bottom, box.Bottom);
            right = Math.Max(right, box.Right);
            top = Math.Max(top, box.Top);
        }

        return any ? new PdfCharBox(start, left, bottom, right, top) : default;
    }

    private void EnsureThumbnailThread()
    {
        lock (_thumbnailGate)
        {
            if (_thumbnailThread is not null)
            {
                return;
            }

            _thumbnailThread = new Thread(ThumbnailLoop)
            {
                IsBackground = true,
                Name = "PdfDesk.Thumbnails",
            };
            _thumbnailThread.Start();
        }
    }

    private void ThumbnailLoop()
    {
        try
        {
            using PdfDocument document = PdfDocument.Open(_path, _password);
            using var renderer = new TileRenderer();

            foreach ((int pageIndex, int userRotation, int targetPixels, Action<ImageSource> ready) in _thumbnailQueue.GetConsumingEnumerable(_thumbnailCts.Token))
            {
                try
                {
                    PdfPageInfo info = document.Pages[pageIndex];
                    double displayWidth = PageTransform.RotatedSize(info.WidthPoints, info.HeightPoints, userRotation).Width;
                    int bucket = ZoomMath.ScaleBucket(targetPixels / Math.Max(1.0, displayWidth));
                    var request = new TileRequest(
                        new TileKey(pageIndex, bucket, info.TotalRotation(userRotation), 0, 0),
                        0,
                        RenderPriority.Thumbnail,
                        Scheduler.Generation);

                    TilePixels? pixels = renderer.Render(document, request);
                    if (pixels is null)
                    {
                        continue;
                    }

                    _dispatcher.TryEnqueue(() =>
                    {
                        try
                        {
                            var bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
                            using (Stream stream = bitmap.PixelBuffer.AsStream())
                            {
                                stream.Write(pixels.Buffer, 0, pixels.Buffer.Length);
                            }

                            bitmap.Invalidate();
                            CacheThumbnail(pageIndex, userRotation, bitmap);
                            ready(bitmap);
                        }
                        catch
                        {
                            // A failed thumbnail must not break the reader.
                        }
                    });
                }
                catch
                {
                    // Skip unreadable pages.
                }
            }
        }
        catch
        {
            // Thumbnails are optional; the main reader still works.
        }
    }

    private void OnTileReady(TileKey key)
    {
        lock (_pendingGate)
        {
            _pending.Remove(key);
        }

        _dispatcher.TryEnqueue(() => RepaintRequested?.Invoke());
    }

    private void OnTileFailed(TileKey key, Exception exception)
    {
        lock (_pendingGate)
        {
            _pending.Remove(key);
            if (_rejected.Count < MaxRejectedTiles)
            {
                // 这一档比例下该瓦片确实产不出像素（页不可读 / 超出尺寸上限），
                // 重试不会有不同结果；缩放或旋转后 InvalidateTiles 会清掉。
                _rejected.Add(key);
            }
        }
    }

    private void OnTileDropped(TileKey key)
    {
        // 被新 generation 取代：只释放占位，允许下次视口更新重新请求。
        lock (_pendingGate)
        {
            _pending.Remove(key);
        }
    }

    private void OnWorkerFailed(Exception exception)
    {
        // Worker startup failure leaves tiles blank; the UI stays responsive.
    }

    private void InvalidateTiles()
    {
        Scheduler.SetGeneration();
        lock (_pendingGate)
        {
            _pending.Clear();
            _rejected.Clear();
        }

        _highlightCache.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeOcr();
        Scheduler.Dispose();
        Cache.Clear();
        Document.Dispose();

        _thumbnailCts.Cancel();
        _thumbnailQueue.CompleteAdding();
        _thumbnailThread?.Join(1500);
        _thumbnailQueue.Dispose();
        _thumbnailCts.Dispose();
    }
}
