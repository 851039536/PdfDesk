using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfDesk.App.ViewModels;
using PdfDesk.Pdf;
using PdfDesk.Rendering;
using PdfDesk.Selection;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace PdfDesk.App.Controls;

public sealed partial class PdfCanvasHost : UserControl
{
    private readonly Dictionary<TileKey, CanvasBitmap> _bitmaps = new();
    private readonly Dictionary<TileKey, ColorMatrixEffect> _effects = new();
    private readonly Dictionary<int, (int Rotation, CanvasBitmap Bitmap)> _placeholderBitmaps = new();
    private readonly Dictionary<int, ColorMatrixEffect> _placeholderEffects = new();
    private readonly Dictionary<int, PdfTextPage> _selectionPages = new();
    private readonly Dictionary<int, PageTextLayout> _selectionLayouts = new();
    private readonly Dictionary<int, List<HighlightRect>> _selectionRectsByPage = new();
    private (int Page, HighlightRect Rect)? _ocrHighlight;
    private readonly Dictionary<int, List<PdfLink>> _linkCache = new();
    private const int IdcArrow = 32512;
    private const int IdcHand = 32649;
    private static IntPtr _handCursor;
    private static IntPtr _arrowCursor;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, int cursorId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);
    private const int MaxSelectionPages = SelectionRange.MaxPages;

    /// <summary>暗色阅读的反相矩阵：RGB 取反后整体提亮，黑白灰保持中性。高清瓦片与低清整页共用。</summary>
    private static readonly Matrix5x4 DarkInvertMatrix = new()
    {
        M11 = -0.9f,
        M22 = -0.9f,
        M33 = -0.9f,
        M44 = 1f,
        M51 = 0.95f,
        M52 = 0.95f,
        M53 = 0.95f,
        M54 = 0f,
    };
    private DocumentTabViewModel? _viewModel;
    private int _anchorPage = -1;
    private int _anchorIndex = -1;
    private int _selectionTargetPage = -1;
    private int _selectionTargetIndex = -1;
    private bool _selectionDirty;
    private string? _selectionText;
    private bool _selecting;
    private bool _dark;
    private bool _firstDrawLogged;
    private int _lastSavedPage = -1;
    private Point _pressPoint;
    private PdfLink? _pendingLink;
    private int _hoverPage = -1;
    private PdfLink? _hoverLink;
    private double? _pendingScrollOffset;
    private int _pendingPage = -1;
    private double? _pendingViewOffset;
    private double? _pendingViewX;
    private bool _pendingViewAnimated;
    private double _lastDpi;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _restoreTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _saveTimer;
    private double _pendingSaveOffset = -1;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _wheelTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoScrollTimer;
    private double _autoScrollDelta;
    private int _autoScrollTicks;
    private Point _lastPointerPosition;
    private double _wheelTargetOffset;
    private bool _wheelAnimating;

    public PdfCanvasHost()
    {
        InitializeComponent();
        App.Log("PdfCanvasHost ctor");
        Spacer.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnScrollerWheel), handledEventsToo: false);
        Scroller.PointerPressed += OnPointerPressed;
        Scroller.PointerMoved += OnPointerMoved;
        Scroller.PointerReleased += OnPointerReleased;
        Scroller.DoubleTapped += OnDoubleTapped;
        Scroller.PointerCaptureLost += (_, _) =>
        {
            _selecting = false;
            StopEdgeAutoScroll();
        };
        Canvas.Loaded += (_, _) =>
        {
            ApplyPendingRestore();
            Canvas.Invalidate();
        };
        // TabView 切换标签时也可能把内容移出可视树，所以这里只释放可重建的资源；
        // 与文档生命周期的解绑由 Close() 在标签关闭时完成。
        Unloaded += (_, _) =>
        {
            ClearSelection();
            DisposeGpuResources();
        };
    }

    public event Action? ViewStateChanged;

    public DocumentTabViewModel? ViewModel => _viewModel;

    public double VerticalOffset => Scroller.VerticalOffset;

    public bool HasSelection => !string.IsNullOrEmpty(_selectionText);

    /// <summary>当前页（跟随最后一次跳转/续读），供「翻译本页」「识别本页」使用。</summary>
    public int CurrentPage => _viewModel?.CurrentPage ?? 0;

    /// <summary>
    /// 当前选区的文本。拖选过程中只重建高亮矩形，文本要到松手/复制时才拼接；
    /// 翻译取词也要在这里按需构建一次，但绝不能顺手改写剪贴板。
    /// </summary>
    public string GetSelectionText()
    {
        if (string.IsNullOrEmpty(_selectionText) && _anchorPage >= 0 && _selectionTargetPage >= 0)
        {
            ApplySelection(rebuildText: true);
        }

        return _selectionText ?? "";
    }

    public void SetViewModel(DocumentTabViewModel viewModel)
    {
        App.Log("PdfCanvasHost.SetViewModel");
        ClearSelection();
        _ocrHighlight = null;
        if (_viewModel is not null)
        {
            _viewModel.RepaintRequested -= OnRepaintRequested;
            _viewModel.LayoutChanged -= OnLayoutChanged;
        }

        _viewModel = viewModel;
        _viewModel.RepaintRequested += OnRepaintRequested;
        _viewModel.LayoutChanged += OnLayoutChanged;
        _pendingScrollOffset = viewModel.RestorePosition?.ScrollOffset;
        _pendingPage = viewModel.RestorePosition?.PageIndex ?? 0;
        UpdateSpacer();
        EnsureRestoreTimer();

        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyPendingRestore();
            RequestTiles();
            Canvas.Invalidate();
        });
    }

    /// <summary>
    /// Releases everything that is tied to the document: native text pages, GPU
    /// bitmaps, timers and the view-model subscriptions. Must run before the
    /// view-model (and therefore the PDFium document) is disposed.
    /// </summary>
    public void Close()
    {
        StopWheelAnimation();
        StopEdgeAutoScroll();
        _restoreTimer?.Stop();
        FlushPositionSave();
        ClearSelection();
        DisposeGpuResources();
        _ocrHighlight = null;
        _linkCache.Clear();
        _hoverPage = -1;
        _hoverLink = null;
        _pendingLink = null;
        SetHandCursor(false);

        if (_viewModel is not null)
        {
            _viewModel.RepaintRequested -= OnRepaintRequested;
            _viewModel.LayoutChanged -= OnLayoutChanged;
            _viewModel = null;
        }
    }

    private void EnsureRestoreTimer()
    {
        if (_restoreTimer is not null)
        {
            _restoreTimer.Start();
            return;
        }

        _restoreTimer = DispatcherQueue.CreateTimer();
        _restoreTimer.Interval = TimeSpan.FromMilliseconds(60);
        _restoreTimer.Tick += (_, _) =>
        {
            if (ApplyPendingRestore())
            {
                _restoreTimer?.Stop();
            }
        };
        _restoreTimer.Start();
    }

    private bool ApplyPendingRestore()
    {
        if (_viewModel is null || Canvas.ActualHeight <= 0)
        {
            return false;
        }

        bool waiting = false;
        UpdateSpacer();

        // Zoom/rotation and link jumps compute their target from the new layout, which is
        // taller/shorter than the extent the ScrollViewer still reports for a few frames.
        // ChangeView clamps to the current extent, so apply those targets here once the
        // layout has produced enough scrollable height (same guard as restoring a position).
        if (_pendingViewOffset is double || _pendingViewX is double)
        {
            bool yWaiting = _pendingViewOffset is double viewY
                && viewY > 0.5 && Scroller.ScrollableHeight + 1 < viewY;
            bool xWaiting = _pendingViewX is double viewX
                && viewX > 0.5 && Scroller.ScrollableWidth + 1 < viewX;
            if (yWaiting || xWaiting)
            {
                waiting = true;
            }
            else
            {
                double? targetX = _pendingViewX;
                double? targetY = _pendingViewOffset;
                StopWheelAnimation();
                Scroller.ChangeView(targetX, targetY, null, disableAnimation: !_pendingViewAnimated);
                _pendingViewX = null;
                _pendingViewOffset = null;
            }
        }

        if (_pendingScrollOffset is null && _pendingPage < 0)
        {
            return !waiting;
        }

        double offset = _pendingScrollOffset is > 0
            ? _pendingScrollOffset.Value
            : Math.Max(0, _viewModel.Layout.GetPageRect(Math.Clamp(_pendingPage, 0, _viewModel.PageCount - 1)).Top - 8);

        // The ScrollViewer clamps to its current extent; wait until layout has
        // produced enough scrollable height for the saved offset.
        if (offset > 0.5 && Scroller.ScrollableHeight + 1 < offset)
        {
            return false;
        }

        StopWheelAnimation();
        Scroller.ChangeView(null, offset, null, disableAnimation: true);
        _pendingScrollOffset = null;
        _pendingPage = -1;
        return !waiting;
    }

    /// <summary>
    /// Applies a vertical offset once the ScrollViewer's extent can hold it. Changing the
    /// extent (zoom, rotation) is asynchronous; calling <see cref="ScrollViewer.ChangeView"/>
    /// in the same turn clamps the offset to the old extent and silently drops the user
    /// several pages away from where they were reading.
    /// </summary>
    private void ChangeOffsetWhenReady(double offset, bool animated)
    {
        ChangeViewWhenReady(null, offset, animated);
    }

    /// <summary>
    /// Applies a horizontal/vertical offset once the ScrollViewer's extent can hold it.
    /// Changing the extent (zoom, rotation) is asynchronous; calling
    /// <see cref="ScrollViewer.ChangeView"/> in the same turn clamps the offset to the old
    /// extent and silently drops the user several pages away from where they were reading.
    /// </summary>
    private void ChangeViewWhenReady(double? horizontal, double? vertical, bool animated)
    {
        bool xWaiting = horizontal is double x && x > 0.5 && Scroller.ScrollableWidth + 1 < x;
        bool yWaiting = vertical is double y && y > 0.5 && Scroller.ScrollableHeight + 1 < y;
        if (xWaiting || yWaiting)
        {
            StopWheelAnimation();
            if (horizontal is double pendingX)
            {
                _pendingViewX = pendingX;
            }

            if (vertical is double pendingY)
            {
                _pendingViewOffset = pendingY;
            }

            _pendingViewAnimated = animated;
            EnsureRestoreTimer();
            return;
        }

        StopWheelAnimation();
        Scroller.ChangeView(horizontal, vertical, null, disableAnimation: !animated);
    }

    public void SetDark(bool dark)
    {
        if (_dark == dark)
        {
            return;
        }

        _dark = dark;
        DisposeEffects();
        DisposePlaceholders();
        Canvas.Invalidate();
    }

    /// <summary>
    /// Scrolls so a page is visible. <paramref name="offsetInPageDip"/> positions a
    /// specific line (search hit) a third of the way down instead of at the page top.
    /// </summary>
    public void ScrollToPage(int pageIndex, double offsetInPageDip = 0, bool animated = true)
    {
        if (_viewModel is null || _viewModel.PageCount == 0)
        {
            return;
        }

        pageIndex = Math.Clamp(pageIndex, 0, _viewModel.PageCount - 1);
        PageRect rect = _viewModel.Layout.GetPageRect(pageIndex);
        double target = offsetInPageDip > 0
            ? Math.Max(0, rect.Top + offsetInPageDip - Math.Min(Canvas.ActualHeight * 0.3, 160))
            : Math.Max(0, rect.Top - 8);
        StopWheelAnimation();
        ChangeOffsetWhenReady(target, animated);
        _viewModel.SetCurrentPage(pageIndex);
        RequestTiles();
        Canvas.Invalidate();
        ViewStateChanged?.Invoke();
    }

    public void ZoomIn() => ApplyZoomAtCenter(_viewModel is null ? 1.0 : _viewModel.Zoom * 1.2);

    /// <summary>设置/清除 OCR 命中行高亮（<paramref name="pageIndex"/> 小于 0 或 rect 为空表示清除）。</summary>
    public void SetOcrHighlight(int pageIndex, HighlightRect? rect)
    {
        _ocrHighlight = rect is { } value && pageIndex >= 0 ? (pageIndex, value) : null;
        Canvas.Invalidate();
    }

    public void ZoomOut() => ApplyZoomAtCenter(_viewModel is null ? 1.0 : _viewModel.Zoom / 1.2);

    public void FitWidth()
    {
        if (_viewModel is null || _viewModel.PageCount == 0 || Canvas.ActualWidth <= 0)
        {
            return;
        }

        (double width, _) = GetCurrentPageDisplaySize();
        ApplyZoomAtCenter(ZoomMath.FitWidth(Canvas.ActualWidth, width));
        CenterCurrentPageHorizontally();
    }

    public void FitPage()
    {
        if (_viewModel is null || _viewModel.PageCount == 0 || Canvas.ActualWidth <= 0 || Canvas.ActualHeight <= 0)
        {
            return;
        }

        (double width, double height) = GetCurrentPageDisplaySize();
        ApplyZoomAtCenter(ZoomMath.FitPage(Canvas.ActualWidth, Canvas.ActualHeight, width, height));
        ShowCurrentPageFully();
    }

    /// <summary>
    /// Pages are centred inside the widest page of the document. In a document that mixes
    /// portrait and landscape pages, "fit width" can therefore leave the current (narrower)
    /// page partly outside the viewport; scroll horizontally so the whole page is visible.
    /// </summary>
    private void CenterCurrentPageHorizontally()
    {
        if (_viewModel is null)
        {
            return;
        }

        PageRect rect = _viewModel.Layout.GetPageRect(Math.Clamp(_viewModel.CurrentPage, 0, _viewModel.PageCount - 1));
        double target = rect.Left + rect.Width / 2 - Canvas.ActualWidth / 2;
        double max = Math.Max(0, _viewModel.Layout.ContentWidth - Canvas.ActualWidth);
        ChangeViewWhenReady(Math.Clamp(target, 0, max), null, animated: false);
    }

    private void ShowCurrentPageFully()
    {
        if (_viewModel is null)
        {
            return;
        }

        PageRect rect = _viewModel.Layout.GetPageRect(Math.Clamp(_viewModel.CurrentPage, 0, _viewModel.PageCount - 1));
        double targetX = rect.Left + rect.Width / 2 - Canvas.ActualWidth / 2;
        double maxX = Math.Max(0, _viewModel.Layout.ContentWidth - Canvas.ActualWidth);
        ChangeViewWhenReady(Math.Clamp(targetX, 0, maxX), Math.Max(0, rect.Top - 8), animated: false);
    }

    /// <summary>
    /// Display size of the current page including the user's extra rotation: a page
    /// turned by 90°/270° is taller than wide, so "fit width/page" must use the swapped
    /// dimensions instead of the page's own /Rotate-only size.
    /// </summary>
    private (double Width, double Height) GetCurrentPageDisplaySize()
    {
        PdfPageInfo page = _viewModel!.Document.Pages[Math.Clamp(_viewModel.CurrentPage, 0, _viewModel.PageCount - 1)];
        return (_viewModel.UserRotation & 1) == 1
            ? (page.DisplayHeightPoints, page.DisplayWidthPoints)
            : (page.DisplayWidthPoints, page.DisplayHeightPoints);
    }

    public void SetZoom(double zoom) => ApplyZoomAtCenter(zoom);

    public void Rotate()
    {
        if (_viewModel is null)
        {
            return;
        }

        // Rotation changes every page's height, so the ScrollViewer can clamp the old
        // offset before the new layout is applied and <see cref="CurrentPage"/> would
        // already have moved to a different page. Remember where the reader was first.
        int page = _viewModel.CurrentPage;
        _viewModel.Rotate();
        UpdateSpacer();
        // ScrollToPage 内部已经重新排瓦片并触发重绘，这里不再重复一次。
        // 旋转会改变整篇高度，动画中的滚动目标会随布局变化被夹住，直接定位更可靠。
        ScrollToPage(page, animated: false);
    }

    public void CopySelection()
    {
        // 拖选过程中只重建高亮矩形，文本到松手/复制时才拼接。
        if (string.IsNullOrEmpty(_selectionText) && _anchorPage >= 0 && _selectionTargetPage >= 0)
        {
            ApplySelection(rebuildText: true);
        }

        if (string.IsNullOrEmpty(_selectionText))
        {
            Diag("copy skipped: empty selection");
            return;
        }

        try
        {
            var data = new DataPackage();
            data.SetText(_selectionText);
            Clipboard.SetContent(data);
            Diag($"copied {_selectionText.Length} chars");
        }
        catch (Exception ex)
        {
            Diag("copy failed: " + ex.Message);
        }
    }

    private static void Diag(string message)
    {
        if (App.Diagnostics)
        {
            App.Log("diag: " + message);
        }
    }

    private void ApplyZoomAtCenter(double zoom)
    {
        ApplyZoomAt(zoom, Canvas.ActualHeight / 2);
    }

    private void ApplyZoomAt(double zoom, double cursorDip)
    {
        if (_viewModel is null)
        {
            return;
        }

        StopWheelAnimation();
        double oldZoom = _viewModel.Zoom;
        zoom = ZoomMath.Clamp(zoom);
        if (Math.Abs(zoom - oldZoom) < 0.0005)
        {
            return;
        }

        double oldOffset = Scroller.VerticalOffset;
        _viewModel.SetZoom(zoom);
        UpdateSpacer();
        double newOffset = ZoomMath.AnchorOffset(
            oldOffset,
            cursorDip,
            oldZoom,
            zoom,
            _viewModel.Layout.TotalHeight,
            Canvas.ActualHeight);
        ChangeOffsetWhenReady(newOffset, animated: false);
        RequestTiles();
        Canvas.Invalidate();
        ViewStateChanged?.Invoke();
    }

    private void OnRepaintRequested()
    {
        Canvas.Invalidate();
    }

    private void OnLayoutChanged()
    {
        // Zoom/rotation change UnitsPerPoint, so cached highlight rectangles are stale.
        _selectionDirty = true;
        UpdateSpacer();
        Canvas.Invalidate();
    }

    private void UpdateSpacer()
    {
        if (_viewModel is null || Canvas.ActualHeight <= 0)
        {
            return;
        }

        Spacer.Height = Math.Max(_viewModel.Layout.TotalHeight, Canvas.ActualHeight);
        Spacer.Width = Math.Max(_viewModel.Layout.ContentWidth, Canvas.ActualWidth);
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSpacer();
        ApplyPendingRestore();
        RequestTiles();
        Canvas.Invalidate();
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        int page = _viewModel.Layout.GetPageAtOffset(Scroller.VerticalOffset + Math.Min(Canvas.ActualHeight * 0.25, 160));
        _viewModel.SetCurrentPage(page);
        if (page != _lastSavedPage)
        {
            _lastSavedPage = page;
            SchedulePositionSave(Scroller.VerticalOffset);
        }

        RequestTiles();
        Canvas.Invalidate();
        ViewStateChanged?.Invoke();
    }

    /// <summary>
    /// 续读位置延后落地：翻页时每换一页都同步写一次 state.json 会卡住滚动，
    /// 所以攒到滚动停下来再写一次。
    /// </summary>
    private void SchedulePositionSave(double offset)
    {
        _pendingSaveOffset = offset;
        if (_saveTimer is null)
        {
            _saveTimer = DispatcherQueue.CreateTimer();
            _saveTimer.Interval = TimeSpan.FromMilliseconds(700);
            _saveTimer.IsRepeating = false;
            _saveTimer.Tick += (_, _) => FlushPositionSave();
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushPositionSave()
    {
        _saveTimer?.Stop();
        if (_viewModel is not null && _pendingSaveOffset >= 0)
        {
            _viewModel.SavePosition(_pendingSaveOffset);
        }

        _pendingSaveOffset = -1;
    }

    private void RequestTiles()
    {
        if (_viewModel is null || Canvas.ActualWidth <= 0 || Canvas.ActualHeight <= 0)
        {
            return;
        }

        _viewModel.UpdateViewport(
            Scroller.VerticalOffset,
            Canvas.ActualWidth,
            Canvas.ActualHeight,
            Canvas.Dpi,
            Scroller.HorizontalOffset,
            GetHorizontalCenterPad());
    }

    private double GetHorizontalCenterPad()
    {
        if (_viewModel is null)
        {
            return 0;
        }

        return Math.Max(0, (Canvas.ActualWidth - _viewModel.Layout.ContentWidth) / 2);
    }

    private void OnCreateResources(CanvasControl sender, CanvasCreateResourcesEventArgs args)
    {
        App.Log("CanvasControl CreateResources");
        DisposeGpuResources();
    }

    private bool _drawFailureLogged;
    private bool _drawEnteredLogged;

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!_drawEnteredLogged)
        {
            _drawEnteredLogged = true;
            App.Log($"OnDraw entered size={sender.ActualWidth}x{sender.ActualHeight} dpi={sender.Dpi}");
        }

        try
        {
            DrawPage(sender, args);
        }
        catch (Exception ex)
        {
            if (!_drawFailureLogged)
            {
                _drawFailureLogged = true;
                App.Log("Draw failed: " + ex);
            }
        }
    }

    private void DrawPage(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var session = args.DrawingSession;
        DocumentTabViewModel? viewModel = _viewModel;
        double viewportWidth = sender.ActualWidth;
        double viewportHeight = sender.ActualHeight;
        if (viewModel is null || viewportHeight <= 0)
        {
            return;
        }

        EnsureSelectionCurrent();
        TrackDpi(sender.Dpi);

        // 与 App.xaml 的 MacBackgroundBrush 对齐；阴影负责把白页和背景分开，
        // 不需要再画一圈明显的边框。
        Color background = _dark ? Color.FromArgb(255, 28, 28, 30) : Color.FromArgb(255, 245, 245, 247);
        Color pageColor = _dark ? Color.FromArgb(255, 24, 24, 24) : Colors.White;
        Color borderColor = _dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(10, 0, 0, 0);
        session.Clear(background);
        if (!_firstDrawLogged)
        {
            _firstDrawLogged = true;
            App.Log($"First draw dpi={sender.Dpi} size={viewportWidth}x{viewportHeight}");
        }

        double offset = Scroller.VerticalOffset;
        double horizontalOffset = Scroller.HorizontalOffset;
        double centerPad = GetHorizontalCenterPad();
        int bucket = viewModel.GetScaleBucket(sender.Dpi);
        double unitsPerPoint = viewModel.Layout.UnitsPerPoint;
        // Tiles are 1:1 bitmaps; landing them on fractional device pixels makes
        // Direct2D bilinear-resample every tile and softens text.
        double dipPerDevicePixel = sender.Dpi > 0 ? 96.0 / sender.Dpi : 1.0;
        static double Snap(double dip, double pixelSize) =>
            Math.Round(dip / pixelSize) * pixelSize;

        (int first, int last) = viewModel.Layout.GetVisibleRange(offset, viewportHeight);
        if (first < 0)
        {
            PruneBitmaps(null);
            return;
        }

        var visibleKeys = new HashSet<TileKey>();
        var visiblePages = new HashSet<int>();
        for (int pageIndex = first; pageIndex <= last; pageIndex++)
        {
            PageRect rect = viewModel.Layout.GetPageRect(pageIndex);
            double pageTop = Snap(rect.Top - offset, dipPerDevicePixel);
            double pageLeft = Snap(rect.Left + centerPad - horizontalOffset, dipPerDevicePixel);
            if (pageTop > viewportHeight || pageTop + rect.Height < 0 ||
                pageLeft > viewportWidth || pageLeft + rect.Width < 0)
            {
                continue;
            }

            visiblePages.Add(pageIndex);
            var pageBounds = new Rect(pageLeft, pageTop, rect.Width, rect.Height);
            DrawPageShadow(session, pageBounds, _dark);
            session.FillRectangle(pageBounds, pageColor);

            PdfPageInfo info = viewModel.Document.Pages[pageIndex];
            int rotation = info.TotalRotation(viewModel.UserRotation);
            if (App.Diagnostics && !_linkCache.ContainsKey(pageIndex))
            {
                // PDFDESK_DIAG: warming the link cache proves the annotation scan works
                // and writes the per-page link count to startup.log.
                _ = GetLinks(pageIndex);
            }
            (double rotatedWidth, double rotatedHeight) = PageTransform.RotatedSize(
                info.WidthPoints,
                info.HeightPoints,
                viewModel.UserRotation);
            // 高清瓦片往往要几十毫秒才到，先铺整页低清图，缩放/旋转/首次打开都不会看到白页。
            DrawPlaceholder(session, viewModel, pageIndex, rotation, pageBounds);

            TileGrid grid = TileGrid.For(rotatedWidth, rotatedHeight, bucket, unitsPerPoint);
            int columns = grid.Columns;
            int rows = grid.Rows;
            double dipPerTilePixel = grid.DipPerTilePixel;

            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    var key = new TileKey(pageIndex, bucket, rotation, column, row);
                    visibleKeys.Add(key);

                    if (!_bitmaps.ContainsKey(key))
                    {
                        TilePixels? pixels = viewModel.TryGetTile(key);
                        if (pixels is null)
                        {
                            continue;
                        }

                        UploadTile(key, pixels);
                    }

                    if (!_bitmaps.TryGetValue(key, out CanvasBitmap? bitmap))
                    {
                        continue;
                    }

                    var destination = new Rect(
                        pageLeft + column * TileRenderer.TileSize * dipPerTilePixel,
                        pageTop + row * TileRenderer.TileSize * dipPerTilePixel,
                        bitmap.SizeInPixels.Width * dipPerTilePixel,
                        bitmap.SizeInPixels.Height * dipPerTilePixel);

                    // DrawImage's Rect-destination overload is not present in every
                    // Win2D build; scaling via the session transform is equivalent.
                    Matrix3x2 previous = session.Transform;
                    session.Transform =
                        Matrix3x2.CreateScale((float)dipPerTilePixel) *
                        Matrix3x2.CreateTranslation((float)destination.X, (float)destination.Y);

                    if (_dark)
                    {
                        session.DrawImage(GetEffect(key, bitmap), 0f, 0f);
                    }
                    else
                    {
                        session.DrawImage(bitmap, 0f, 0f);
                    }

                    session.Transform = previous;
                }
            }

            foreach (HighlightRect highlight in viewModel.GetSearchHighlights(pageIndex, unitsPerPoint))
            {
                Color color = highlight.IsCurrent
                    ? Color.FromArgb(150, 255, 152, 0)
                    : Color.FromArgb(90, 255, 235, 59);
                session.FillRectangle(
                    new Rect(pageLeft + highlight.X, pageTop + highlight.Y, highlight.Width, highlight.Height),
                    color);
            }

            // OCR 命中行：绿色半透明底 + 细边框，和黄色搜索高亮区分开
            if (_ocrHighlight is { } ocrHighlight && ocrHighlight.Page == pageIndex)
            {
                var ocrRect = new Rect(
                    pageLeft + ocrHighlight.Rect.X, pageTop + ocrHighlight.Rect.Y,
                    ocrHighlight.Rect.Width, ocrHighlight.Rect.Height);
                session.FillRectangle(ocrRect, Color.FromArgb(70, 0, 170, 120));
                session.DrawRectangle(ocrRect, Color.FromArgb(190, 0, 140, 100), 1.2f);
            }

            if (_selectionRectsByPage.TryGetValue(pageIndex, out List<HighlightRect>? selectionRects))
            {
                foreach (HighlightRect highlight in selectionRects)
                {
                    session.FillRectangle(
                        new Rect(pageLeft + highlight.X, pageTop + highlight.Y, highlight.Width, highlight.Height),
                        Color.FromArgb(110, 0, 120, 215));
                }
            }

            if (_hoverPage == pageIndex && _hoverLink is PdfLink hoverLink)
            {
                HighlightRect hover = HighlightRect.FromBox(
                    new PdfCharBox(0, hoverLink.Left, hoverLink.Bottom, hoverLink.Right, hoverLink.Top),
                    info,
                    viewModel.UserRotation,
                    unitsPerPoint,
                    current: false);
                session.FillRectangle(
                    new Rect(pageLeft + hover.X, pageTop + hover.Y, hover.Width, hover.Height),
                    Color.FromArgb(36, 0, 120, 215));
            }

            // 边框最后画，否则会被瓦片压住半个像素。
            session.DrawRectangle(pageBounds, borderColor, 1f);
        }

        // 相邻页的低清图也留着：滚进下一页时立刻有内容，不必等一次上传。
        if (first > 0)
        {
            visiblePages.Add(first - 1);
        }

        if (last + 1 < viewModel.PageCount)
        {
            visiblePages.Add(last + 1);
        }

        PruneBitmaps(visibleKeys, visiblePages);
    }

    /// <summary>
    /// 页面的柔和投影。用多层低透明度矩形由内向外衰减，代替硬边框：
    /// 白页在浅灰背景上自然浮起来，同时每帧只多几次 FillRectangle。
    /// 先画大范围淡层再画贴边浓层，叠出来的边缘更接近 Mac 的软阴影。
    /// </summary>
    private static void DrawPageShadow(CanvasDrawingSession session, Rect page, bool dark)
    {
        // (扩散像素, 该层 alpha)；总量控制在 ~30 以内，避免叠完发黑。
        (int Spread, byte Alpha)[] layers = dark
            ? [(8, 4), (5, 6), (3, 9), (1, 12)]
            : [(8, 3), (5, 5), (3, 7), (1, 10)];

        for (int i = 0; i < layers.Length; i++)
        {
            (int spread, byte alpha) = layers[i];
            session.FillRectangle(
                new Rect(page.X - spread, page.Y + 1, page.Width + spread * 2, page.Height + spread * 2),
                Color.FromArgb(alpha, 0, 0, 0));
        }
    }

    /// <summary>
    /// Paints the cached whole-page low-resolution image under the sharp tiles.
    /// Missing tiles then show blurry-but-readable content instead of white.
    /// </summary>
    private void DrawPlaceholder(
        CanvasDrawingSession session,
        DocumentTabViewModel viewModel,
        int pageIndex,
        int rotation,
        Rect pageBounds)
    {
        if (_placeholderBitmaps.TryGetValue(pageIndex, out var entry) && entry.Rotation != rotation)
        {
            DisposePlaceholder(pageIndex);
        }

        if (!_placeholderBitmaps.TryGetValue(pageIndex, out entry))
        {
            TilePixels? pixels = viewModel.TryGetPlaceholder(pageIndex, out int keyRotation);
            if (pixels is null || keyRotation != rotation)
            {
                return;
            }

            try
            {
                entry = (rotation, CanvasBitmap.CreateFromBytes(
                    Canvas,
                    pixels.Buffer,
                    pixels.Width,
                    pixels.Height,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    96f,
                    CanvasAlphaMode.Premultiplied));
                _placeholderBitmaps[pageIndex] = entry;
            }
            catch (Exception ex)
            {
                App.Log($"placeholder upload failed page={pageIndex}: {ex.Message}");
                return;
            }
        }

        float scaleX = (float)(pageBounds.Width / Math.Max(1, entry.Bitmap.SizeInPixels.Width));
        float scaleY = (float)(pageBounds.Height / Math.Max(1, entry.Bitmap.SizeInPixels.Height));
        Matrix3x2 previous = session.Transform;
        session.Transform =
            Matrix3x2.CreateScale(scaleX, scaleY) *
            Matrix3x2.CreateTranslation((float)pageBounds.X, (float)pageBounds.Y);
        if (_dark)
        {
            session.DrawImage(GetPlaceholderEffect(pageIndex, entry.Bitmap), 0f, 0f);
        }
        else
        {
            session.DrawImage(entry.Bitmap, 0f, 0f);
        }

        session.Transform = previous;
    }

    private ColorMatrixEffect GetPlaceholderEffect(int pageIndex, CanvasBitmap bitmap)
    {
        return GetDarkEffect(_placeholderEffects, pageIndex, bitmap);
    }

    /// <summary>Cached dark-reading effect for one source bitmap (tile or whole-page placeholder).</summary>
    private static ColorMatrixEffect GetDarkEffect<TKey>(
        Dictionary<TKey, ColorMatrixEffect> cache,
        TKey key,
        CanvasBitmap bitmap)
        where TKey : notnull
    {
        if (cache.TryGetValue(key, out ColorMatrixEffect? effect))
        {
            return effect;
        }

        effect = new ColorMatrixEffect
        {
            Source = bitmap,
            ColorMatrix = DarkInvertMatrix,
        };
        cache[key] = effect;
        return effect;
    }

    private void DisposePlaceholder(int pageIndex)
    {
        if (_placeholderBitmaps.Remove(pageIndex, out var entry))
        {
            entry.Bitmap.Dispose();
        }

        if (_placeholderEffects.Remove(pageIndex, out ColorMatrixEffect? effect))
        {
            effect.Dispose();
        }
    }

    private void DisposePlaceholders()
    {
        foreach (var entry in _placeholderBitmaps.Values)
        {
            entry.Bitmap.Dispose();
        }

        _placeholderBitmaps.Clear();
        foreach (ColorMatrixEffect effect in _placeholderEffects.Values)
        {
            effect.Dispose();
        }

        _placeholderEffects.Clear();
    }

    /// <summary>
    /// Win2D rebuilds its swap chain when the rasterization scale changes (moving the
    /// window to a display with another DPI). DIP sizes stay identical there, so
    /// SizeChanged never fires and no new tiles would be requested — the page used to
    /// go blank until the user scrolled. Re-schedule tiles when the DPI moves.
    /// </summary>
    private void TrackDpi(double dpi)
    {
        if (dpi <= 0)
        {
            return;
        }

        if (_lastDpi <= 0)
        {
            _lastDpi = dpi;
            return;
        }

        if (Math.Abs(dpi - _lastDpi) < 0.5)
        {
            return;
        }

        _lastDpi = dpi;
        App.Log($"canvas dpi changed to {dpi:0.#}, re-requesting tiles");
        DispatcherQueue.TryEnqueue(() =>
        {
            DisposeGpuResources();
            RequestTiles();
            Canvas.Invalidate();
        });
    }

    private void UploadTile(TileKey key, TilePixels pixels)
    {
        try
        {
            CanvasBitmap bitmap = CanvasBitmap.CreateFromBytes(
                Canvas,
                pixels.Buffer,
                pixels.Width,
                pixels.Height,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                96f,
                CanvasAlphaMode.Premultiplied);
            _bitmaps[key] = bitmap;
        }
        catch (Exception ex)
        {
            App.Log($"tile upload failed {key}: {ex.Message}");
            // Skip a tile that cannot be uploaded; the CPU cache still has it.
        }
    }

    private ColorMatrixEffect GetEffect(TileKey key, CanvasBitmap bitmap)
    {
        return GetDarkEffect(_effects, key, bitmap);
    }

    private void PruneBitmaps(HashSet<TileKey>? visibleKeys, HashSet<int>? visiblePages = null)
    {
        List<TileKey> stale = _bitmaps.Keys.Where(k => visibleKeys is null || !visibleKeys.Contains(k)).ToList();
        foreach (TileKey key in stale)
        {
            DisposeTile(key);
        }

        if (visiblePages is null)
        {
            DisposePlaceholders();
        }
        else
        {
            List<int> stalePages = _placeholderBitmaps.Keys.Where(p => !visiblePages.Contains(p)).ToList();
            foreach (int pageIndex in stalePages)
            {
                DisposePlaceholder(pageIndex);
            }
        }

        if (_effects.Count > _bitmaps.Count * 2)
        {
            DisposeEffects();
        }
    }

    private void DisposeTile(TileKey key)
    {
        if (_bitmaps.Remove(key, out CanvasBitmap? bitmap))
        {
            bitmap.Dispose();
        }

        if (_effects.Remove(key, out ColorMatrixEffect? effect))
        {
            effect.Dispose();
        }
    }

    private void DisposeEffects()
    {
        foreach (ColorMatrixEffect effect in _effects.Values)
        {
            effect.Dispose();
        }

        _effects.Clear();
    }

    private void DisposeGpuResources()
    {
        DisposeEffects();
        DisposePlaceholders();
        foreach (CanvasBitmap bitmap in _bitmaps.Values)
        {
            bitmap.Dispose();
        }

        _bitmaps.Clear();
    }

    private void OnScrollerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        int delta = e.GetCurrentPoint(Scroller).Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        Diag($"wheel evt delta={delta} mods={e.KeyModifiers}");

        if ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0)
        {
            double cursor = e.GetCurrentPoint(Canvas).Position.Y;
            double factor = delta > 0 ? 1.15 : 1 / 1.15;
            ApplyZoomAt(_viewModel.Zoom * factor, cursor);
            e.Handled = true;
            return;
        }

        if ((e.KeyModifiers & VirtualKeyModifiers.Shift) != 0)
        {
            // Keep the built-in horizontal wheel scrolling.
            return;
        }

        double step = Math.Clamp(Canvas.ActualHeight * 0.14, 72, 140);
        double from = _wheelAnimating ? _wheelTargetOffset : Scroller.VerticalOffset;
        double max = Math.Max(0, Scroller.ScrollableHeight);
        _wheelTargetOffset = Math.Clamp(from - delta / 120.0 * step, 0, max);
        Diag($"wheel delta={delta} h={Canvas.ActualHeight:0} step={step:0.0} from={from:0.0} target={_wheelTargetOffset:0.0} max={max:0.0}");
        StartWheelAnimation();
        e.Handled = true;
    }

    private void StartWheelAnimation()
    {
        if (_wheelTimer is null)
        {
            _wheelTimer = DispatcherQueue.CreateTimer();
            _wheelTimer.Interval = TimeSpan.FromMilliseconds(15);
            _wheelTimer.Tick += (_, _) => TickWheelAnimation();
        }

        if (!_wheelAnimating)
        {
            _wheelAnimating = true;
            _wheelTimer.Start();
        }
    }

    private void TickWheelAnimation()
    {
        if (_viewModel is null || !_wheelAnimating)
        {
            StopWheelAnimation();
            return;
        }

        double current = Scroller.VerticalOffset;
        double remaining = _wheelTargetOffset - current;
        if (Math.Abs(remaining) < 0.5)
        {
            Scroller.ChangeView(null, _wheelTargetOffset, null, disableAnimation: true);
            StopWheelAnimation();
            return;
        }

        Scroller.ChangeView(null, current + remaining * 0.35, null, disableAnimation: true);
    }

    private void StopWheelAnimation()
    {
        _wheelAnimating = false;
        _wheelTimer?.Stop();
        _wheelTargetOffset = Scroller.VerticalOffset;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_viewModel is null || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            return;
        }

        var point = e.GetCurrentPoint(Scroller);
        Diag($"pointer {e.Pointer.PointerDeviceType} left={point.Properties.IsLeftButtonPressed} " +
             $"at={point.Position.X:0},{point.Position.Y:0}");
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pressPoint = point.Position;
        _pendingLink = null;

        if (!TryGetPagePoint(point.Position, out int pageIndex, out double pageX, out double pageY))
        {
            return;
        }

        // 链接优先于选词：点链接不产生 1 个字符的选区，松手未拖动时才跳转。
        if (TryGetLinkAt(point.Position, out _, out PdfLink link))
        {
            _pendingLink = link;
            e.Handled = true;
            return;
        }

        PageTextLayout? layout = GetSelectionLayout(pageIndex);
        if (layout is null || layout.Lines.Count == 0)
        {
            return;
        }

        // 点在页内空白（页边距、行间大空隙）：只清掉旧选区，不要把锚点硬拉到页首。
        int anchor = layout.FindIndexAt(pageX, pageY, allowClamp: false);
        if (anchor < 0)
        {
            Diag($"anchor blank page={pageIndex} at={pageX:0},{pageY:0}");
            ClearSelection();
            Canvas.Invalidate();
            return;
        }

        if (IsShiftDown() && _anchorPage >= 0)
        {
            // Shift+点击：保留锚点，把目标移到点击位置，仍可继续拖动调整。
            _selectionTargetPage = pageIndex;
            _selectionTargetIndex = anchor;
            _selecting = true;
            Scroller.CapturePointer(e.Pointer);
            ApplySelection(rebuildText: true);
            Canvas.Invalidate();
            e.Handled = true;
            return;
        }

        ClearSelection();
        _anchorPage = pageIndex;
        _anchorIndex = anchor;
        Diag($"anchor page={_anchorPage} index={_anchorIndex}");
        _selecting = true;
        Scroller.CapturePointer(e.Pointer);
        UpdateSelection(pageIndex, _anchorIndex);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        Point position = e.GetCurrentPoint(Scroller).Position;
        _lastPointerPosition = position;

        if (!_selecting)
        {
            // 按下链接后拖开：取消这次点击，避免误跳转。
            if (_pendingLink is not null && Distance(position, _pressPoint) > 4)
            {
                _pendingLink = null;
            }

            UpdateLinkHover(position);
            return;
        }

        Diag($"pointer move at={position.X:0},{position.Y:0}");
        if (!TryGetPagePoint(position, out int pageIndex, out double pageX, out double pageY))
        {
            // 拖到页面外（上下留白或视口边缘）：先按边缘自动滚动，选区在滚动中继续延伸。
            UpdateEdgeAutoScroll(position);
            return;
        }

        UpdateEdgeAutoScroll(position);

        PageTextLayout? layout = GetSelectionLayout(pageIndex);
        if (layout is null)
        {
            return;
        }

        // 拖选时永远吸附到最近的一行/字符：指针滑到行间空白、页面边距也不会跳成页首/页末。
        int current = layout.FindIndexAt(pageX, pageY, allowClamp: true);
        if (current < 0)
        {
            return;
        }

        UpdateSelection(pageIndex, current);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Point position = e.GetCurrentPoint(Scroller).Position;

        if (_pendingLink is PdfLink link)
        {
            _pendingLink = null;
            if (Distance(position, _pressPoint) <= 4)
            {
                FollowLink(link);
            }

            e.Handled = true;
            return;
        }

        if (!_selecting)
        {
            return;
        }

        Diag($"pointer release at={position.X:0},{position.Y:0}");
        _selecting = false;
        StopEdgeAutoScroll();
        Scroller.ReleasePointerCapture(e.Pointer);
        // 松手后才生成选区文本（工具栏/Ctrl+C 直接可用）。
        ApplySelection(rebuildText: true);
        e.Handled = true;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        Point position = e.GetPosition(Scroller);
        if (!TryGetPagePoint(position, out int pageIndex, out double pageX, out double pageY))
        {
            return;
        }

        PageTextLayout? layout = GetSelectionLayout(pageIndex);
        if (layout is null)
        {
            return;
        }

        int index = layout.FindIndexAt(pageX, pageY, allowClamp: false);
        if (index < 0)
        {
            return;
        }

        PdfTextPage? textPage = GetSelectionTextPage(pageIndex);
        if (textPage is null)
        {
            return;
        }

        (int start, int count) = SelectionRange.ExpandToWord(
            i => textPage.GetChar(i),
            textPage.CharCount,
            index);
        if (count <= 0)
        {
            return;
        }

        _selecting = false;
        _anchorPage = pageIndex;
        _anchorIndex = start;
        _selectionTargetPage = pageIndex;
        _selectionTargetIndex = start + count - 1;
        ApplySelection(rebuildText: true);
        Canvas.Invalidate();
        Diag($"double tap word page={pageIndex} start={start} count={count}");
        e.Handled = true;
    }

    /// <summary>
    /// While dragging a selection near the top/bottom edge, scroll continuously so the
    /// selection can extend past the viewport (SumatraPDF / PDF.js behave the same).
    /// </summary>
    private void UpdateEdgeAutoScroll(Point position)
    {
        const double edgeMargin = 28;
        const double maxStepPerTick = 24;

        _lastPointerPosition = position;
        double viewportHeight = Canvas.ActualHeight;
        double delta = 0;
        if (position.Y < edgeMargin)
        {
            delta = -Math.Min(maxStepPerTick, edgeMargin - position.Y);
        }
        else if (position.Y > viewportHeight - edgeMargin)
        {
            delta = Math.Min(maxStepPerTick, position.Y - (viewportHeight - edgeMargin));
        }

        if (Math.Abs(delta) < 0.5)
        {
            StopEdgeAutoScroll();
            return;
        }

        // 指针停在边缘时 WinUI 会因为内容滚动不断补发 PointerMoved；
        // 每次重复 Start() 会把计时器相位重置，永远等不到 20 ms，所以只在必要时启动。
        if (Math.Abs(_autoScrollDelta - delta) < 0.1 && _autoScrollTimer?.IsRunning == true)
        {
            return;
        }

        _autoScrollDelta = delta;
        if (_autoScrollTimer is null)
        {
            _autoScrollTimer = DispatcherQueue.CreateTimer();
            _autoScrollTimer.Interval = TimeSpan.FromMilliseconds(20);
            _autoScrollTimer.Tick += (_, _) => TickEdgeAutoScroll();
        }

        Diag($"autoscroll y={position.Y:0} viewport={viewportHeight:0} delta={delta:0}");
        if (!_autoScrollTimer.IsRunning)
        {
            _autoScrollTimer.Start();
        }
    }

    private void TickEdgeAutoScroll()
    {
        _autoScrollTicks++;
        if (_viewModel is null || !_selecting || Math.Abs(_autoScrollDelta) < 0.5)
        {
            StopEdgeAutoScroll();
            return;
        }

        double current = Scroller.VerticalOffset;
        double target = Math.Clamp(current + _autoScrollDelta, 0, Math.Max(0, Scroller.ScrollableHeight));
        if (_autoScrollTicks % 20 == 0)
        {
            Diag($"autoscroll tick cur={current:0} target={target:0} max={Scroller.ScrollableHeight:0} delta={_autoScrollDelta:0}");
        }

        if (Math.Abs(target - current) < 0.5)
        {
            return;
        }

        Scroller.ChangeView(null, target, null, disableAnimation: true);

        // 滚动后指针下的文档位置变了，选区目标跟着走（文本仍然只在松手时拼接）。
        if (!TryGetPagePoint(_lastPointerPosition, out int pageIndex, out double pageX, out double pageY))
        {
            return;
        }

        PageTextLayout? layout = GetSelectionLayout(pageIndex);
        if (layout is null)
        {
            return;
        }

        int index = layout.FindIndexAt(pageX, pageY, allowClamp: true);
        if (index < 0)
        {
            return;
        }

        UpdateSelection(pageIndex, index);
    }

    private void StopEdgeAutoScroll()
    {
        _autoScrollDelta = 0;
        _autoScrollTimer?.Stop();
    }

    /// <summary>Selects the whole document (capped to the selection page limit).</summary>
    public void SelectAll()
    {
        if (_viewModel is null || _viewModel.PageCount == 0)
        {
            return;
        }

        int lastPage = Math.Min(_viewModel.PageCount - 1, MaxSelectionPages - 1);
        PdfTextPage? lastTextPage = GetSelectionTextPage(lastPage);
        _selecting = false;
        _anchorPage = 0;
        _anchorIndex = 0;
        _selectionTargetPage = lastPage;
        _selectionTargetIndex = lastTextPage is null ? 0 : Math.Max(0, lastTextPage.CharCount - 1);
        ApplySelection(rebuildText: true);
        Canvas.Invalidate();
        Diag($"select all pages=0..{lastPage} chars={_selectionText?.Length ?? 0}");
    }

    private static bool IsShiftDown()
    {
        return (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
    }

    private static double Distance(Point a, Point b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Link annotations of a page, cached: hover hit-testing runs on every mouse move.</summary>
    private IReadOnlyList<PdfLink> GetLinks(int pageIndex)
    {
        if (_linkCache.TryGetValue(pageIndex, out List<PdfLink>? cached))
        {
            return cached;
        }

        List<PdfLink> links;
        try
        {
            links = _viewModel is null ? [] : [.. _viewModel.Document.GetLinks(pageIndex)];
        }
        catch
        {
            links = [];
        }

        _linkCache[pageIndex] = links;
        Diag($"links page={pageIndex} count={links.Count}");
        return links;
    }

    private bool TryGetLinkAt(Point viewPoint, out int pageIndex, out PdfLink link)
    {
        pageIndex = -1;
        link = default;
        if (!TryGetPagePoint(viewPoint, out pageIndex, out double pageX, out double pageY))
        {
            return false;
        }

        PdfLink? hit = PdfLink.FindAt(GetLinks(pageIndex), pageX, pageY);
        if (hit is null)
        {
            return false;
        }

        link = hit.Value;
        return true;
    }

    private void UpdateLinkHover(Point position)
    {
        bool overLink = TryGetLinkAt(position, out int pageIndex, out PdfLink link);
        int nextPage = overLink ? pageIndex : -1;
        PdfLink? nextLink = overLink ? link : null;
        if (_hoverPage == nextPage && Nullable.Equals(_hoverLink, nextLink))
        {
            return;
        }

        _hoverPage = nextPage;
        _hoverLink = nextLink;
        SetHandCursor(overLink);
        Canvas.Invalidate();
    }

    private void SetHandCursor(bool hand)
    {
        // 光标只能设在最上层可命中元素上（ScrollViewer），而它是 sealed、没有公开的
        // Cursor 属性；用 Win32 SetCursor 在鼠标移动时切换是 WinUI 3 里最省的做法。
        try
        {
            IntPtr cursor = hand
                ? (_handCursor != IntPtr.Zero ? _handCursor : _handCursor = LoadCursor(IntPtr.Zero, IdcHand))
                : (_arrowCursor != IntPtr.Zero ? _arrowCursor : _arrowCursor = LoadCursor(IntPtr.Zero, IdcArrow));
            if (cursor != IntPtr.Zero)
            {
                SetCursor(cursor);
            }
        }
        catch
        {
            // The cursor is cosmetic; never let it break input handling.
        }
    }

    private void FollowLink(PdfLink link)
    {
        if (link.IsExternal)
        {
            LinkLauncher.Open(link.Uri);
            return;
        }

        if (link.DestinationPage < 0 || _viewModel is null)
        {
            return;
        }

        double offsetInPage = 0;
        if (link.DestinationYPoints > 0 && link.DestinationPage < _viewModel.PageCount)
        {
            PdfPageInfo info = _viewModel.Document.Pages[link.DestinationPage];
            int rotation = info.TotalRotation(_viewModel.UserRotation);
            (_, double y) = PageTransform.PageToView(
                0,
                link.DestinationYPoints,
                info.RawWidthPoints,
                info.RawHeightPoints,
                rotation,
                _viewModel.Layout.UnitsPerPoint);
            offsetInPage = y;
        }

        Diag($"follow link page={link.DestinationPage} offset={offsetInPage:0}");
        ScrollToPage(link.DestinationPage, offsetInPage);
    }

    private void UpdateSelection(int targetPage, int targetIndex)
    {
        if (_viewModel is null || _anchorPage < 0)
        {
            return;
        }

        _selectionTargetPage = targetPage;
        _selectionTargetIndex = targetIndex;
        // 拖选期间每个 pointer move 都拼全文会跨原生调用跑 O(字符) 次，长选区直接掉帧。
        ApplySelection(rebuildText: false);
        Canvas.Invalidate();
    }

    /// <summary>
    /// Rebuilds the highlight rectangles of the current anchor/target pair when the
    /// layout changed underneath them. Text is left untouched: zoom and rotation do
    /// not change what is selected, only where it is drawn.
    /// </summary>
    private void EnsureSelectionCurrent()
    {
        if (!_selectionDirty)
        {
            return;
        }

        _selectionDirty = false;
        if (_anchorPage < 0 || _selectionTargetPage < 0)
        {
            return;
        }

        ApplySelection(rebuildText: false);
    }

    private void ApplySelection(bool rebuildText)
    {
        if (_viewModel is null || _anchorPage < 0 || _selectionTargetPage < 0)
        {
            return;
        }

        IReadOnlyList<SelectionSpan> spans = SelectionRange.Build(
            _anchorPage,
            _anchorIndex,
            _selectionTargetPage,
            _selectionTargetIndex,
            page => GetSelectionTextPage(page)?.CharCount ?? 0,
            MaxSelectionPages);

        _selectionRectsByPage.Clear();

        foreach (SelectionSpan span in spans)
        {
            PdfTextPage? textPage = GetSelectionTextPage(span.PageIndex);
            if (textPage is null || span.Count <= 0)
            {
                continue;
            }

            _selectionRectsByPage[span.PageIndex] = BuildLineRects(textPage, span);
        }

        if (!rebuildText)
        {
            return;
        }

        string selectionText = SelectionTextBuilder.Build(spans, GetSelectionTextPage);
        _selectionText = selectionText.Length > 0 ? selectionText : null;
        Diag($"selection spans={spans.Count} chars={selectionText.Length}");
    }

    private List<HighlightRect> BuildLineRects(PdfTextPage textPage, SelectionSpan span)
    {
        var lines = new Dictionary<double, (double Left, double Bottom, double Right, double Top)>();
        int end = Math.Min(span.Start + span.Count, textPage.CharCount);
        for (int i = span.Start; i < end; i++)
        {
            PdfCharBox box = textPage.GetCharBox(i);
            if (box.IsEmpty)
            {
                continue;
            }

            double key = Math.Round(box.Bottom * 2) / 2;
            if (lines.TryGetValue(key, out var line))
            {
                lines[key] = (
                    Math.Min(line.Left, box.Left),
                    Math.Min(line.Bottom, box.Bottom),
                    Math.Max(line.Right, box.Right),
                    Math.Max(line.Top, box.Top));
            }
            else
            {
                lines[key] = (box.Left, box.Bottom, box.Right, box.Top);
            }
        }

        PdfPageInfo page = _viewModel!.Document.Pages[span.PageIndex];
        double units = _viewModel.Layout.UnitsPerPoint;

        // Table cells can sit on baselines a fraction of a point apart. Grouping only by
        // rounded bottom then produced two nearly identical rectangles for one visual line,
        // and drawing both made the highlight twice as opaque as a normal line.
        var merged = new List<(double Left, double Bottom, double Right, double Top)>();
        foreach (var line in lines.Values.OrderBy(value => value.Bottom))
        {
            bool combined = false;
            for (int i = 0; i < merged.Count; i++)
            {
                var current = merged[i];
                double overlap = Math.Min(current.Top, line.Top) - Math.Max(current.Bottom, line.Bottom);
                double smaller = Math.Min(current.Top - current.Bottom, line.Top - line.Bottom);
                if (overlap > 0 && smaller > 0 && overlap >= smaller * 0.5)
                {
                    merged[i] = (
                        Math.Min(current.Left, line.Left),
                        Math.Min(current.Bottom, line.Bottom),
                        Math.Max(current.Right, line.Right),
                        Math.Max(current.Top, line.Top));
                    combined = true;
                    break;
                }
            }

            if (!combined)
            {
                merged.Add(line);
            }
        }

        return merged
            .Select(line => HighlightRect.FromBox(
                new PdfCharBox(0, line.Left, line.Bottom, line.Right, line.Top),
                page,
                _viewModel.UserRotation,
                units,
                current: false))
            .ToList();
    }

    private PdfTextPage? GetSelectionTextPage(int pageIndex)
    {
        if (_selectionPages.TryGetValue(pageIndex, out PdfTextPage? cached))
        {
            return cached;
        }

        try
        {
            PdfTextPage created = _viewModel!.Document.CreateTextPage(pageIndex);
            _selectionPages[pageIndex] = created;
            return created;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>行聚类结果按页缓存：拖选期间每次 pointer move 都会命中测试，绝不能重复跑 O(字符) 次原生调用。</summary>
    private PageTextLayout? GetSelectionLayout(int pageIndex)
    {
        if (_selectionLayouts.TryGetValue(pageIndex, out PageTextLayout? cached))
        {
            return cached;
        }

        PdfTextPage? textPage = GetSelectionTextPage(pageIndex);
        if (textPage is null || textPage.CharCount == 0)
        {
            return null;
        }

        var boxes = new PdfCharBox[textPage.CharCount];
        for (int i = 0; i < boxes.Length; i++)
        {
            boxes[i] = textPage.GetCharBox(i);
        }

        PageTextLayout layout = PageTextLayout.Build(boxes);
        _selectionLayouts[pageIndex] = layout;
        return layout;
    }

    private void ClearSelection()
    {
        foreach (PdfTextPage page in _selectionPages.Values)
        {
            page.Dispose();
        }

        _selectionPages.Clear();
        _selectionLayouts.Clear();
        _selectionRectsByPage.Clear();
        _selectionText = null;
        _anchorPage = -1;
        _anchorIndex = -1;
        _selectionTargetPage = -1;
        _selectionTargetIndex = -1;
        _selectionDirty = false;
    }

    private bool TryGetPagePoint(Point viewPoint, out int pageIndex, out double pageX, out double pageY)
    {
        pageIndex = -1;
        pageX = 0;
        pageY = 0;
        if (_viewModel is null || _viewModel.PageCount == 0)
        {
            return false;
        }

        double documentY = Scroller.VerticalOffset + viewPoint.Y;
        pageIndex = _viewModel.Layout.GetPageAtOffset(documentY);
        PageRect rect = _viewModel.Layout.GetPageRect(pageIndex);
        double localX = viewPoint.X + Scroller.HorizontalOffset - GetHorizontalCenterPad() - rect.Left;
        double localY = documentY - rect.Top;
        if (localX < 0 || localY < 0 || localX > rect.Width || localY > rect.Height)
        {
            return false;
        }

        PdfPageInfo info = _viewModel.Document.Pages[pageIndex];
        int rotation = info.TotalRotation(_viewModel.UserRotation);
        (pageX, pageY) = PageTransform.ViewToPage(
            localX,
            localY,
            info.RawWidthPoints,
            info.RawHeightPoints,
            rotation,
            _viewModel.Layout.UnitsPerPoint);
        return true;
    }
}
