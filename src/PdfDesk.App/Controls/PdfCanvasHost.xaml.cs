using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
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

namespace PdfDesk.App.Controls;

public sealed partial class PdfCanvasHost : UserControl
{
    private readonly Dictionary<TileKey, CanvasBitmap> _bitmaps = new();
    private readonly Dictionary<TileKey, ColorMatrixEffect> _effects = new();
    private readonly Dictionary<int, PdfTextPage> _selectionPages = new();
    private readonly Dictionary<int, List<HighlightRect>> _selectionRectsByPage = new();
    private static readonly bool Diagnostics = Environment.GetEnvironmentVariable("PDFDESK_DIAG") == "1";
    private const int MaxSelectionPages = 100;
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
    private double? _pendingScrollOffset;
    private int _pendingPage = -1;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _restoreTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _wheelTimer;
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
        Scroller.PointerCaptureLost += (_, _) => _selecting = false;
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

    public void SetViewModel(DocumentTabViewModel viewModel)
    {
        App.Log("PdfCanvasHost.SetViewModel");
        ClearSelection();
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
        _restoreTimer?.Stop();
        ClearSelection();
        DisposeGpuResources();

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

        if (_pendingScrollOffset is null && _pendingPage < 0)
        {
            return true;
        }

        UpdateSpacer();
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
        return true;
    }

    public void SetDark(bool dark)
    {
        if (_dark == dark)
        {
            return;
        }

        _dark = dark;
        DisposeEffects();
        Canvas.Invalidate();
    }

    public void ScrollToPage(int pageIndex)
    {
        if (_viewModel is null || _viewModel.PageCount == 0)
        {
            return;
        }

        pageIndex = Math.Clamp(pageIndex, 0, _viewModel.PageCount - 1);
        PageRect rect = _viewModel.Layout.GetPageRect(pageIndex);
        StopWheelAnimation();
        Scroller.ChangeView(null, Math.Max(0, rect.Top - 8), null, disableAnimation: false);
        _viewModel.SetCurrentPage(pageIndex);
        RequestTiles();
        Canvas.Invalidate();
        ViewStateChanged?.Invoke();
    }

    public void ZoomIn() => ApplyZoomAtCenter(_viewModel is null ? 1.0 : _viewModel.Zoom * 1.2);

    public void ZoomOut() => ApplyZoomAtCenter(_viewModel is null ? 1.0 : _viewModel.Zoom / 1.2);

    public void FitWidth()
    {
        if (_viewModel is null || _viewModel.PageCount == 0 || Canvas.ActualWidth <= 0)
        {
            return;
        }

        PdfPageInfo page = _viewModel.Document.Pages[Math.Clamp(_viewModel.CurrentPage, 0, _viewModel.PageCount - 1)];
        ApplyZoomAtCenter(ZoomMath.FitWidth(Canvas.ActualWidth, page.DisplayWidthPoints));
    }

    public void FitPage()
    {
        if (_viewModel is null || _viewModel.PageCount == 0 || Canvas.ActualWidth <= 0 || Canvas.ActualHeight <= 0)
        {
            return;
        }

        PdfPageInfo page = _viewModel.Document.Pages[Math.Clamp(_viewModel.CurrentPage, 0, _viewModel.PageCount - 1)];
        ApplyZoomAtCenter(ZoomMath.FitPage(Canvas.ActualWidth, Canvas.ActualHeight, page.DisplayWidthPoints, page.DisplayHeightPoints));
    }

    public void SetZoom(double zoom) => ApplyZoomAtCenter(zoom);

    public void Rotate()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.Rotate();
        UpdateSpacer();
        ScrollToPage(_viewModel.CurrentPage);
        RequestTiles();
        Canvas.Invalidate();
        ViewStateChanged?.Invoke();
    }

    public void CopySelection()
    {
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
        if (Diagnostics)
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
        Scroller.ChangeView(null, newOffset, null, disableAnimation: true);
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
            _viewModel.SavePosition(Scroller.VerticalOffset);
        }

        RequestTiles();
        Canvas.Invalidate();
        ViewStateChanged?.Invoke();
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

        Color background = _dark ? Color.FromArgb(255, 30, 30, 30) : Color.FromArgb(255, 238, 238, 238);
        Color pageColor = _dark ? Color.FromArgb(255, 24, 24, 24) : Colors.White;
        Color borderColor = _dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(35, 0, 0, 0);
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
        double bucketScale = ZoomMath.ScaleFromBucket(bucket);
        double unitsPerPoint = viewModel.Layout.UnitsPerPoint;
        double dipPerTilePixel = unitsPerPoint / bucketScale;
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

            session.FillRectangle(new Rect(pageLeft, pageTop, rect.Width, rect.Height), pageColor);
            session.DrawRectangle(new Rect(pageLeft, pageTop, rect.Width, rect.Height), borderColor, 1f);

            PdfPageInfo info = viewModel.Document.Pages[pageIndex];
            int rotation = (info.Rotation + viewModel.UserRotation) & 3;
            (double rotatedWidth, double rotatedHeight) = PageTransform.RotatedSize(
                info.WidthPoints,
                info.HeightPoints,
                viewModel.UserRotation);
            int columns = Math.Max(1, (int)Math.Ceiling(rotatedWidth * bucketScale / TileRenderer.TileSize));
            int rows = Math.Max(1, (int)Math.Ceiling(rotatedHeight * bucketScale / TileRenderer.TileSize));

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

            if (_selectionRectsByPage.TryGetValue(pageIndex, out List<HighlightRect>? selectionRects))
            {
                foreach (HighlightRect highlight in selectionRects)
                {
                    session.FillRectangle(
                        new Rect(pageLeft + highlight.X, pageTop + highlight.Y, highlight.Width, highlight.Height),
                        Color.FromArgb(110, 0, 120, 215));
                }
            }
        }

        PruneBitmaps(visibleKeys);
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
        if (_effects.TryGetValue(key, out ColorMatrixEffect? effect))
        {
            return effect;
        }

        effect = new ColorMatrixEffect
        {
            Source = bitmap,
            ColorMatrix = new Matrix5x4
            {
                M11 = -0.9f,
                M22 = -0.9f,
                M33 = -0.9f,
                M44 = 1f,
                M51 = 0.95f,
                M52 = 0.95f,
                M53 = 0.95f,
                M54 = 0f,
            },
        };
        _effects[key] = effect;
        return effect;
    }

    private void PruneBitmaps(HashSet<TileKey>? visibleKeys)
    {
        List<TileKey> stale = _bitmaps.Keys.Where(k => visibleKeys is null || !visibleKeys.Contains(k)).ToList();
        foreach (TileKey key in stale)
        {
            DisposeTile(key);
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

        if (!TryGetPagePoint(point.Position, out int pageIndex, out double pageX, out double pageY))
        {
            return;
        }

        ClearSelection();
        PdfTextPage? textPage = GetSelectionTextPage(pageIndex);
        if (textPage is null || textPage.CharCount == 0)
        {
            return;
        }

        int anchor = textPage.GetCharIndexAt(pageX, pageY);
        if (anchor < 0)
        {
            anchor = 0;
        }

        _anchorPage = pageIndex;
        _anchorIndex = Math.Clamp(anchor, 0, textPage.CharCount - 1);
        Diag($"anchor page={_anchorPage} index={_anchorIndex}");
        _selecting = true;
        Scroller.CapturePointer(e.Pointer);
        UpdateSelection(pageIndex, _anchorIndex);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_selecting || _viewModel is null)
        {
            return;
        }

        Point position = e.GetCurrentPoint(Scroller).Position;
        Diag($"pointer move at={position.X:0},{position.Y:0}");
        if (!TryGetPagePoint(position, out int pageIndex, out double pageX, out double pageY))
        {
            return;
        }

        PdfTextPage? textPage = GetSelectionTextPage(pageIndex);
        if (textPage is null || textPage.CharCount == 0)
        {
            return;
        }

        int current = textPage.GetCharIndexAt(pageX, pageY);
        if (current < 0)
        {
            current = pageX < 0 ? 0 : textPage.CharCount - 1;
        }

        UpdateSelection(pageIndex, Math.Clamp(current, 0, textPage.CharCount - 1));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_selecting)
        {
            return;
        }

        Diag($"pointer release at={e.GetCurrentPoint(Scroller).Position.X:0},{e.GetCurrentPoint(Scroller).Position.Y:0}");
        _selecting = false;
        Scroller.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void UpdateSelection(int targetPage, int targetIndex)
    {
        if (_viewModel is null || _anchorPage < 0)
        {
            return;
        }

        _selectionTargetPage = targetPage;
        _selectionTargetIndex = targetIndex;
        ApplySelection(rebuildText: true);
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
        return lines.Values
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

    private void ClearSelection()
    {
        foreach (PdfTextPage page in _selectionPages.Values)
        {
            page.Dispose();
        }

        _selectionPages.Clear();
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
        int rotation = (info.Rotation + _viewModel.UserRotation) & 3;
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
