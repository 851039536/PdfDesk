using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using PdfDesk.App.Services;
using PdfDesk.App.ViewModels;
using PdfDesk.App.Views;
using PdfDesk.Ml.Ocr;
using PdfDesk.Pdf;
using PdfDesk.Storage;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.Graphics;
using WinRT.Interop;

namespace PdfDesk.App;

public sealed partial class MainWindow : Window
{
    private readonly AppStateStore _store;
    private TranslationService? _translation;
    private readonly ObservableCollection<ThumbnailItem> _thumbnails = new();
    private bool _suppressZoomChanged;
    private bool _fullScreen;
    private bool _pageBoxFocused;
    private DocumentTabViewModel? _sideDocument;
    private int _thumbHighlightPage = -1;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cacheStatusTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _fileWatchTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _ocrIdleTimer;
    private readonly Dictionary<TabViewItem, (DateTime WriteUtc, long Length)> _fileStamps = new();
    private readonly HashSet<TabViewItem> _scanPrompted = new();
    private TabViewItem? _pendingChangeTab;

    public MainWindow(AppStateStore store)
    {
        _store = store;
        InitializeComponent();
        Title = "PdfDesk";
        ApplyWindowIcon();
        ThumbList.ItemsSource = _thumbnails;

        ApplyTheme(store.Settings.Theme);
        ResizeWindow(store.Settings.WindowWidth, store.Settings.WindowHeight);
        BuildAccelerators();

        PageBox.GotFocus += (_, _) => _pageBoxFocused = true;
        PageBox.LostFocus += (_, _) => _pageBoxFocused = false;
        RootLayout.KeyDown += OnRootKeyDown;

        // 缓存占用单独用低频率计时器刷新，避免滚动时每帧改写状态栏。
        _cacheStatusTimer = DispatcherQueue.CreateTimer();
        _cacheStatusTimer.Interval = TimeSpan.FromMilliseconds(700);
        _cacheStatusTimer.Tick += (_, _) => UpdateCacheStatus();
        _cacheStatusTimer.Start();

        // 磁盘上的 PDF 被覆盖（另存/编译产物替换）时提示重新加载，F5 手动重载。
        _fileWatchTimer = DispatcherQueue.CreateTimer();
        _fileWatchTimer.Interval = TimeSpan.FromSeconds(2);
        _fileWatchTimer.Tick += (_, _) => CheckFileChanges();
        _fileWatchTimer.Start();

        // OCR 模型约 300 MB：README 承诺空闲 5 分钟释放，这里真正落地（以前只实现了
        // ReleaseIfIdle，却没有任何调用方，识别一次后模型会常驻到进程退出）。
        _ocrIdleTimer = DispatcherQueue.CreateTimer();
        _ocrIdleTimer.Interval = TimeSpan.FromMinutes(1);
        _ocrIdleTimer.IsRepeating = true;
        _ocrIdleTimer.Tick += (_, _) =>
        {
            // ReleaseIfIdle 与推理共用一把锁：放到线程池，避免识别进行中时卡住 UI。
            _ = Task.Run(() =>
            {
                if (OcrEngine.Shared.ReleaseIfIdle(TimeSpan.FromMinutes(5)))
                {
                    TrimManagedMemory();
                    App.Log("released idle OCR engine");
                }
            });
        };
        _ocrIdleTimer.Start();

        Closed += OnClosed;
    }

    // 无包 WinUI 3 应用不会自动把 exe 图标画到标题栏，这里显式设置，
    // 顺带保证任务栏、Alt-Tab 与 exe 资源使用同一个图标。
    private void ApplyWindowIcon()
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
            else
            {
                App.Log("App icon missing: " + iconPath);
            }
        }
        catch (Exception ex)
        {
            App.Log("SetIcon failed: " + ex.Message);
        }
    }

    private PdfTabView? ActiveView => Tabs.SelectedItem is TabViewItem { Content: PdfTabView view } ? view : null;

    private DocumentTabViewModel? ActiveDocument => ActiveView?.ViewModel;

    /// <summary>翻译服务按需创建：冷启动不读模型、不建引擎。</summary>
    private TranslationService Translation => _translation ??= CreateTranslation();

    private TranslationService CreateTranslation()
    {
        var service = new TranslationService(_store);
        try
        {
            service.SetOffline(new PdfDesk.Ml.Translation.OfflineTranslationService(service.OfflineRoot));
        }
        catch (Exception ex)
        {
            App.Log("offline translation init failed: " + ex);
        }

        return service;
    }

    /// <summary>打开与重载共用的标签页装配：订阅状态回调，并把当前暗色阅读设置同步下去。</summary>
    private PdfTabView CreateTabView(DocumentTabViewModel viewModel)
    {
        viewModel.PageInfoProgressChanged += UpdateStatus;
        var view = new PdfTabView(viewModel, Translation);
        view.SetDark(_store.Settings.DarkReading);
        viewModel.DarkReading = _store.Settings.DarkReading;
        view.ViewStateChanged += UpdateStatus;
        view.SettingsRequested += () => _ = ShowTranslationSettingsAsync();
        viewModel.OcrProgress += (done, total) => OnOcrProgress(viewModel, done, total);
        viewModel.OcrStatus += status =>
        {
            if (ReferenceEquals(ActiveDocument, viewModel))
            {
                StatusText.Text = status;
            }
        };
        return view;
    }

    private void OnOcrProgress(DocumentTabViewModel document, int done, int total)
    {
        if (!ReferenceEquals(ActiveDocument, document))
        {
            return;
        }

        if (done < 0)
        {
            UpdateStatus();
            return;
        }

        StatusText.Text = $"识别中 {done}/{total} 页…（再次点「识别全文」取消）";
    }

    private async Task ShowTranslationSettingsAsync()
    {
        if (!await EnsureXamlRootAsync())
        {
            return;
        }

        var dialog = new TranslationSettingsDialog(Translation)
        {
            XamlRoot = RootLayout.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// 关闭标签页的顺序有硬约束：先存续读位置、关视图（释放 GPU 位图与原生文本页），
    /// 最后才释放 PDFium 文档。关闭标签与关窗必须共用这一份。
    /// </summary>
    private static void TeardownTab(TabViewItem tab)
    {
        if (tab.Content is PdfTabView view)
        {
            view.SavePosition();
            view.Close();
            view.ViewModel.Dispose();
        }
    }

    private AppWindow GetAppWindow()
    {
        IntPtr handle = WindowNative.GetWindowHandle(this);
        return AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
    }

    public async Task OpenFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            await ShowMessageAsync("无法打开", "文件不存在：" + path);
            return;
        }

        foreach (object item in Tabs.TabItems)
        {
            if (item is TabViewItem existing
                && existing.Content is PdfTabView view
                && string.Equals(view.ViewModel.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                Tabs.SelectedItem = existing;
                existing.StartBringIntoView();
                return;
            }
        }

        string? password = null;
        while (true)
        {
            try
            {
                var viewModel = DocumentTabViewModel.OpenIncremental(
                    Path.GetFullPath(path),
                    password,
                    _store,
                    _store.GetPosition(path));
                App.Log("document view model created");

                PdfTabView view = CreateTabView(viewModel);
                App.Log("pdf tab view created");

                var tab = new TabViewItem
                {
                    Header = viewModel.Title,
                    Content = view,
                    Tag = viewModel,
                    IsClosable = true,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    IconSource = new SymbolIconSource { Symbol = Symbol.Document },
                };

                Tabs.TabItems.Add(tab);
                Tabs.SelectedItem = tab;
                App.Log("tab added");
                _fileStamps[tab] = StampOf(path);
                _scanPrompted.Remove(tab);
                EmptyState.Visibility = Visibility.Collapsed;
                _store.AddRecent(path);
                RefreshSidePane(viewModel);
                UpdateStatus();
                UpdateWindowTitle();
                MaybePromptScan(tab);
                return;
            }
            catch (PdfiumException ex) when (ex.IsPasswordError)
            {
                password = await PromptPasswordAsync(path);
                if (password is null)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                App.Log("open failed: " + ex);
                await ShowMessageAsync("无法打开", ex.Message);
                return;
            }
        }
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        _ = PickAndOpenAsync();
    }

    private async Task PickAndOpenAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".pdf");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        IReadOnlyList<StorageFile> files = await picker.PickMultipleFilesAsync();
        foreach (StorageFile file in files)
        {
            await OpenFileAsync(file.Path);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
        App.Log($"drop received: {items.Count} items");
        foreach (IStorageItem item in items)
        {
            if (item is StorageFile file && file.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                App.Log("drop open: " + file.Path);
                await OpenFileAsync(file.Path);
            }
        }
    }

    private void OnRecentFlyoutOpening(object? sender, object e)
    {
        RecentFlyout.Items.Clear();
        List<string> files = _store.State.RecentFiles.Where(File.Exists).Take(10).ToList();
        if (files.Count == 0)
        {
            RecentFlyout.Items.Add(new MenuFlyoutItem { Text = "（暂无最近文件）", IsEnabled = false });
            return;
        }

        foreach (string path in files)
        {
            var item = new MenuFlyoutItem
            {
                Text = Path.GetFileName(path),
                Tag = path,
            };
            ToolTipService.SetToolTip(item, path);
            item.Click += (_, _) => _ = OpenFileAsync(path);
            RecentFlyout.Items.Add(item);
        }

        RecentFlyout.Items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = "清除记录" };
        clear.Click += (_, _) =>
        {
            _store.State.RecentFiles.Clear();
            _store.SaveState();
        };
        RecentFlyout.Items.Add(clear);
    }

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioMenuFlyoutItem { Tag: string theme })
        {
            _store.Settings.Theme = theme;
            _store.SaveSettings();
            ApplyTheme(theme);
        }
    }

    private void OnCacheClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioMenuFlyoutItem { Tag: string value } && int.TryParse(value, out int megabytes))
        {
            _store.Settings.TileCacheMegabytes = megabytes;
            _store.SaveSettings();
        }
    }

    private void OnOpenSettingsFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", _store.Directory)
            {
                UseShellExecute = true,
            });
        }
        catch
        {
            // Opening Explorer is best-effort.
        }
    }

    private void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        CloseTab(args.Tab);
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DocumentTabViewModel? document = ActiveDocument;
        if (document is not null)
        {
            RefreshSidePane(document);
        }

        UpdateStatus();
        UpdateWindowTitle();
        MaybePromptScan(Tabs.SelectedItem as TabViewItem);
    }

    /// <summary>
    /// 打开疑似扫描件时提示识别：只检查第 1 页的文字层，成本是一次文本页创建；
    /// 每个标签只提示一次（用户点「忽略」后不再骚扰）。
    /// </summary>
    private void MaybePromptScan(TabViewItem? tab)
    {
        if (tab?.Content is not PdfTabView view || !_store.Settings.OcrPromptOnScan)
        {
            return;
        }

        if (!_scanPrompted.Add(tab))
        {
            return;
        }

        if (view.ViewModel.HasTextLayer(0))
        {
            return;
        }

        ScanBar.Title = $"这看起来是扫描件：{view.ViewModel.Title}";
        ScanBar.Message = "识别文字后才能搜索、复制和翻译扫描页。";
        ScanBar.IsOpen = true;
    }

    private void UpdateWindowTitle()
    {
        DocumentTabViewModel? document = ActiveDocument;
        Title = document is null ? "PdfDesk" : $"{document.Title} — PdfDesk";
    }

    private static (DateTime WriteUtc, long Length) StampOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (DateTime.MinValue, -1);
        }
        catch
        {
            return (DateTime.MinValue, -2);
        }
    }

    /// <summary>
    /// Polls the open documents' file stamps. Cheap enough (a stat per tab every 2 s)
    /// and avoids FileSystemWatcher edge cases with editors that replace files.
    /// </summary>
    private void CheckFileChanges()
    {
        if (_pendingChangeTab is not null || Tabs.TabItems.Count == 0)
        {
            return;
        }

        foreach (object item in Tabs.TabItems)
        {
            if (item is not TabViewItem tab || tab.Content is not PdfTabView view)
            {
                continue;
            }

            string path = view.ViewModel.FilePath;
            if (!_fileStamps.TryGetValue(tab, out var known))
            {
                _fileStamps[tab] = StampOf(path);
                _scanPrompted.Remove(tab);
                continue;
            }

            var current = StampOf(path);
            if (current == known)
            {
                continue;
            }

            if (App.Diagnostics)
            {
                App.Log($"file stamp changed {Path.GetFileName(path)} {known.WriteUtc:O}/{known.Length} -> {current.WriteUtc:O}/{current.Length}");
            }

            _pendingChangeTab = tab;
            FileChangeBar.Message = $"{Path.GetFileName(path)} 已在磁盘上修改，重新加载可看到最新内容（F5）。";
            FileChangeBar.IsOpen = true;
            App.Log("file changed on disk: " + path);
            return;
        }
    }

    private void OnFileChangeBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        // 用户选择忽略：把当前状态记成快照，避免每 2 秒重复弹同一份文件。
        if (_pendingChangeTab is not null && _pendingChangeTab.Content is PdfTabView view)
        {
            _fileStamps[_pendingChangeTab] = StampOf(view.ViewModel.FilePath);
        }

        _pendingChangeTab = null;
    }

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        _ = ReloadTabAsync(_pendingChangeTab ?? Tabs.SelectedItem as TabViewItem);
    }

    /// <summary>
    /// Rebuilds a tab in place from the file on disk, keeping zoom/rotation/position.
    /// The old view is closed before its view-model (and PDFium document) is disposed.
    /// </summary>
    private async Task ReloadTabAsync(TabViewItem? tab)
    {
        if (tab?.Content is not PdfTabView oldView)
        {
            return;
        }

        DocumentTabViewModel oldDocument = oldView.ViewModel;
        string path = oldDocument.FilePath;
        if (!File.Exists(path))
        {
            await ShowMessageAsync("无法重新加载", "文件已不存在：" + path);
            return;
        }

        var position = new ReadingPosition
        {
            Zoom = oldDocument.Zoom,
            Rotation = oldDocument.UserRotation,
            PageIndex = oldDocument.CurrentPage,
            ScrollOffset = oldView.VerticalOffset,
        };

        string? password = oldDocument.Password;
        while (true)
        {
            try
            {
                var viewModel = DocumentTabViewModel.OpenIncremental(path, password, _store, position);
                PdfTabView view = CreateTabView(viewModel);

                tab.Content = view;
                tab.Tag = viewModel;
                tab.Header = viewModel.Title;

                oldView.Close();
                oldDocument.Dispose();

                _fileStamps[tab] = StampOf(path);
                _scanPrompted.Remove(tab);
                _pendingChangeTab = null;
                FileChangeBar.IsOpen = false;

                if (ReferenceEquals(Tabs.SelectedItem, tab))
                {
                    RefreshSidePane(viewModel, force: true);
                    UpdateStatus();
                    UpdateWindowTitle();
                }

                App.Log("reloaded " + path);
                return;
            }
            catch (PdfiumException ex) when (ex.IsPasswordError)
            {
                password = await PromptPasswordAsync(path);
                if (password is null)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                App.Log("reload failed: " + ex);
                await ShowMessageAsync("无法重新加载", ex.Message);
                return;
            }
        }
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e)
    {
        ActiveView?.ZoomIn();
        UpdateStatus();
    }

    private void OnZoomOutClick(object sender, RoutedEventArgs e)
    {
        ActiveView?.ZoomOut();
        UpdateStatus();
    }

    private void OnZoomPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressZoomChanged || ActiveView is not PdfTabView view)
        {
            return;
        }

        if (ZoomBox.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        switch (tag)
        {
            case "fitwidth":
                view.ZoomFitWidth();
                break;
            case "fitpage":
                view.ZoomFitPage();
                break;
            default:
                if (double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double zoom))
                {
                    view.SetZoom(zoom);
                }

                break;
        }

        UpdateStatus();
    }

    private void OnRotateClick(object sender, RoutedEventArgs e)
    {
        ActiveView?.Rotate();
        // 旋转会改变缩略图版面，重建侧栏（缓存里同角度的图可直接复用）。
        if (ActiveDocument is not null)
        {
            RefreshSidePane(ActiveDocument, force: true);
        }

        UpdateStatus();
    }

    private void OnFindClick(object sender, RoutedEventArgs e)
    {
        ActiveView?.ToggleSearch();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        ActiveView?.CopySelection();
    }

    private void OnTranslateClick(object sender, RoutedEventArgs e)
    {
        _ = ActiveView?.TranslateSelectionAsync();
    }

    private void OnBilingualClick(object sender, RoutedEventArgs e)
    {
        _ = ActiveView?.ToggleBilingualAsync();
    }

    private void OnOcrClick(object sender, RoutedEventArgs e)
    {
        _ = ActiveView?.RecognizePageAsync();
    }

    private void OnOcrAllClick(object sender, RoutedEventArgs e) => ToggleDocumentOcr();

    /// <summary>「识别全文」是开关：运行中再按一次等于取消（已识别的页会保留）。</summary>
    private void ToggleDocumentOcr()
    {
        DocumentTabViewModel? document = ActiveDocument;
        if (document is null)
        {
            return;
        }

        if (document.IsDocumentOcrRunning)
        {
            document.CancelDocumentOcr();
            StatusText.Text = "正在取消识别…";
            return;
        }

        _ = ActiveView?.RecognizeDocumentAsync();
    }

    private void OnScanRecognizePageClick(object sender, RoutedEventArgs e)
    {
        ScanBar.IsOpen = false;
        _ = ActiveView?.RecognizePageAsync();
    }

    private void OnScanRecognizeAllClick(object sender, RoutedEventArgs e)
    {
        ScanBar.IsOpen = false;
        _ = ActiveView?.RecognizeDocumentAsync();
    }

    private void OnScanIgnoreClick(object sender, RoutedEventArgs e)
    {
        ScanBar.IsOpen = false;
    }

    private void OnScanBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        // 用户关掉提示后本次会话不再弹同一标签
    }

    private void OnTranslationSettingsClick(object sender, RoutedEventArgs e)
    {
        _ = ShowTranslationSettingsAsync();
    }

    private void OnSidebarClick(object sender, RoutedEventArgs e)
    {
        bool show = SidebarToggle.IsChecked == true;
        SidePane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = show ? new GridLength(310) : new GridLength(0);
        if (show && ActiveDocument is not null)
        {
            RefreshSidePane(ActiveDocument);
        }
    }

    private void OnSideTabClick(object sender, RoutedEventArgs e)
    {
        bool outline = (sender as Button)?.Tag as string == "outline";
        OutlineTree.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        ThumbList.Visibility = outline ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnDarkClick(object sender, RoutedEventArgs e)
    {
        bool dark = DarkToggle.IsChecked == true;
        _store.Settings.DarkReading = dark;
        _store.SaveSettings();

        foreach (object item in Tabs.TabItems)
        {
            if (item is TabViewItem { Content: PdfTabView view })
            {
                view.ViewModel.DarkReading = dark;
                view.SetDark(dark);
            }
        }
    }

    private void OnPageBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || ActiveView is not PdfTabView view)
        {
            return;
        }

        e.Handled = true;
        if (int.TryParse(PageBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int page))
        {
            view.ScrollToPage(page - 1);
        }

        UpdateStatus();
    }

    private void OnOutlineItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not OutlineItem outline)
        {
            return;
        }

        if (outline.PageIndex >= 0)
        {
            ActiveView?.ScrollToPage(outline.PageIndex);
            UpdateStatus();
            return;
        }

        if (outline.Uri is not null)
        {
            LinkLauncher.Open(outline.Uri);
        }
    }

    private void OnThumbContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not ThumbnailItem item || item.Requested)
        {
            return;
        }

        PdfTabView? view = ActiveView;
        if (view is null || item.PageIndex >= view.ViewModel.PageCount)
        {
            return;
        }

        item.Requested = true;
        ImageSource? cached = view.ViewModel.TryGetThumbnail(item.PageIndex);
        if (cached is not null)
        {
            item.Image = cached;
            return;
        }

        view.ViewModel.RequestThumbnail(item.PageIndex, ThumbnailPixelWidth(), source => item.Image = source);
    }

    private void OnThumbSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThumbList.SelectedItem is ThumbnailItem item && ActiveView is PdfTabView view)
        {
            view.ScrollToPage(item.PageIndex);
            ThumbList.SelectedItem = null;
            UpdateStatus();
        }
    }

    private void RefreshSidePane(DocumentTabViewModel document, bool force = false)
    {
        // 同一份文档切标签回来时只更新高亮，不重建 2000 个条目、也不重渲染缩略图。
        if (!force && ReferenceEquals(_sideDocument, document) && _thumbnails.Count == document.PageCount)
        {
            UpdateThumbHighlight(document.CurrentPage);
            return;
        }

        _sideDocument = document;
        try
        {
            OutlineTree.ItemsSource = document.Document.GetOutline().Select(ToOutlineItem).ToList();
        }
        catch
        {
            OutlineTree.ItemsSource = null;
        }

        _thumbHighlightPage = -1;
        _thumbnails.Clear();
        for (int i = 0; i < document.PageCount; i++)
        {
            PdfPageInfo page = document.Document.Pages[i];
            var item = new ThumbnailItem
            {
                PageIndex = i,
                Label = page.Label ?? $"第 {i + 1} 页",
                SizeLabel = $"{page.DisplayWidthPoints:0} × {page.DisplayHeightPoints:0} pt",
            };

            ImageSource? cached = document.TryGetThumbnail(i);
            if (cached is not null)
            {
                item.Image = cached;
                item.Requested = true;
            }

            _thumbnails.Add(item);
        }

        UpdateThumbHighlight(document.CurrentPage);
    }

    /// <summary>Thumbnails render at the size they are displayed at (88 DIP) instead of a fixed 300 px.</summary>
    private int ThumbnailPixelWidth()
    {
        double scale = RootLayout.XamlRoot?.RasterizationScale ?? 1.0;
        return (int)Math.Clamp(Math.Ceiling(88 * scale), 96, 512);
    }

    private void UpdateThumbHighlight(int pageIndex)
    {
        if (_thumbHighlightPage == pageIndex)
        {
            return;
        }

        if ((uint)_thumbHighlightPage < (uint)_thumbnails.Count)
        {
            _thumbnails[_thumbHighlightPage].SetCurrent(false);
        }

        _thumbHighlightPage = pageIndex;
        if ((uint)pageIndex >= (uint)_thumbnails.Count)
        {
            return;
        }

        ThumbnailItem item = _thumbnails[pageIndex];
        item.SetCurrent(true);
        if (SidePane.Visibility == Visibility.Visible && ThumbList.Visibility == Visibility.Visible)
        {
            ThumbList.ScrollIntoView(item);
        }
    }

    private static OutlineItem ToOutlineItem(PdfOutlineNode node)
    {
        return new OutlineItem
        {
            Title = string.IsNullOrWhiteSpace(node.Title) ? "(无标题)" : node.Title,
            PageIndex = node.PageIndex,
            Uri = node.Uri,
            Children = node.Children.Select(ToOutlineItem).ToList(),
        };
    }

    private void UpdateStatus()
    {
        DocumentTabViewModel? document = ActiveDocument;
        if (document is null)
        {
            if (StatusText.Text != "就绪")
            {
                StatusText.Text = "就绪";
            }

            if (PageCountText.Text.Length > 0)
            {
                PageCountText.Text = string.Empty;
            }

            if (CacheText.Text.Length > 0)
            {
                CacheText.Text = string.Empty;
            }

            return;
        }

        if (!_pageBoxFocused)
        {
            string pageText = (document.CurrentPage + 1).ToString(CultureInfo.InvariantCulture);
            if (PageBox.Text != pageText)
            {
                PageBox.Text = pageText;
            }
        }

        string countText = $"/ {document.PageCount}";
        if (PageCountText.Text != countText)
        {
            PageCountText.Text = countText;
        }

        int preset = FindZoomPreset(document.Zoom);
        if (ZoomBox.SelectedIndex != preset)
        {
            _suppressZoomChanged = true;
            ZoomBox.SelectedIndex = preset;
            _suppressZoomChanged = false;
        }

        // 适应宽度/Ctrl+滚轮会得到 87% 这类非预设比例，ComboBox 没有匹配项时显示空白；
        // 用占位文本把实际比例显示出来。
        string zoomText = $"{document.Zoom * 100:0}%";
        if (preset < 0 && ZoomBox.PlaceholderText != zoomText)
        {
            ZoomBox.PlaceholderText = zoomText;
        }

        // 滚动时每帧都写 LiveRegion 会让读屏器和布局白跑；文本没变就不赋值。
        string status =
            $"第 {document.CurrentPage + 1} / {document.PageCount} 页 · {document.Zoom * 100:0}% · {document.Title}";
        if (!document.PageInfosComplete)
        {
            status += $" · 解析页信息 {document.LoadedPageInfoCount}/{document.PageCount}";
        }

        if (StatusText.Text != status)
        {
            StatusText.Text = status;
        }

        // 缓存占用变化频繁，单独放右侧由计时器刷新。
        UpdateCacheStatus();

        UpdateThumbHighlight(document.CurrentPage);
    }

    private void UpdateCacheStatus()
    {
        DocumentTabViewModel? document = ActiveDocument;
        string cacheText = document is null ? string.Empty : $"缓存 {document.Cache.Bytes / 1048576} MB";
        if (CacheText.Text != cacheText)
        {
            CacheText.Text = cacheText;
        }
    }

    /// <summary>
    /// 缩放下拉框里当前比例对应的项下标；-1 表示不是预设值（如「适应宽度」得到的 87%）。
    /// 直接读 ComboBox 的实际项，档位只在 XAML 里定义一份。
    /// </summary>
    private int FindZoomPreset(double zoom)
    {
        for (int i = 0; i < ZoomBox.Items.Count; i++)
        {
            if (ZoomBox.Items[i] is ComboBoxItem { Tag: string tag }
                && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double preset)
                && Math.Abs(preset - zoom) < 0.01)
            {
                return i;
            }
        }

        return -1;
    }

    private void BuildAccelerators()
    {
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, () => _ = PickAndOpenAsync());
        AddAccelerator(VirtualKey.W, VirtualKeyModifiers.Control, CloseCurrentTab);
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => ActiveView?.FocusSearch());
        AddAccelerator(VirtualKey.F3, VirtualKeyModifiers.None, () => ActiveView?.MoveSearch(1));
        AddAccelerator(VirtualKey.F3, VirtualKeyModifiers.Shift, () => ActiveView?.MoveSearch(-1));
        AddAccelerator(VirtualKey.G, VirtualKeyModifiers.Control, () => PageBox.Focus(FocusState.Programmatic));
        AddAccelerator(VirtualKey.Number0, VirtualKeyModifiers.Control, () => { ActiveView?.ZoomFitPage(); UpdateStatus(); });
        AddAccelerator(VirtualKey.Number1, VirtualKeyModifiers.Control, () => { ActiveView?.SetZoom(1.0); UpdateStatus(); });
        AddAccelerator(VirtualKey.Add, VirtualKeyModifiers.Control, () => { ActiveView?.ZoomIn(); UpdateStatus(); });
        AddAccelerator(VirtualKey.Subtract, VirtualKeyModifiers.Control, () => { ActiveView?.ZoomOut(); UpdateStatus(); });
        // 主键盘区的 Ctrl+= / Ctrl+- 与提示文案一致（小键盘的 Add/Subtract 走上面两条）。
        AddAccelerator((VirtualKey)0xBB, VirtualKeyModifiers.Control, () => { ActiveView?.ZoomIn(); UpdateStatus(); });
        AddAccelerator((VirtualKey)0xBD, VirtualKeyModifiers.Control, () => { ActiveView?.ZoomOut(); UpdateStatus(); });
        AddAccelerator(VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleDark);
        AddAccelerator(VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            () => _ = ActiveView?.TranslateSelectionAsync());
        AddAccelerator(VirtualKey.B, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            () => _ = ActiveView?.ToggleBilingualAsync());
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            () => _ = ActiveView?.RecognizePageAsync());
        AddAccelerator(VirtualKey.R, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleDocumentOcr);
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control, () =>
        {
            if (!IsTextInputFocused())
            {
                ActiveView?.CopySelection();
            }
        });
        AddAccelerator(VirtualKey.Insert, VirtualKeyModifiers.Control, () =>
        {
            if (!IsTextInputFocused())
            {
                ActiveView?.CopySelection();
            }
        });
        AddAccelerator(VirtualKey.A, VirtualKeyModifiers.Control, () =>
        {
            if (!IsTextInputFocused())
            {
                ActiveView?.SelectAll();
            }
        });
        AddAccelerator(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
        AddAccelerator(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = ReloadTabAsync(Tabs.SelectedItem as TabViewItem));
    }

    /// <summary>
    /// Ctrl+C 的兜底通路：加速键在某些焦点场景下不触发（如 TabView 内容刚切换），
    /// 这里在根布局的 KeyDown 再兜一次；输入框内的 Ctrl+C 交给控件自己处理。
    /// </summary>
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool control = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        if (e.Key != VirtualKey.C || !control || IsTextInputFocused())
        {
            return;
        }

        ActiveView?.CopySelection();
        e.Handled = true;
    }

    private bool IsTextInputFocused()
    {
        if (RootLayout.XamlRoot is null)
        {
            return false;
        }

        return FocusManager.GetFocusedElement(RootLayout.XamlRoot) is TextBox;
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            action();
        };
        RootLayout.KeyboardAccelerators.Add(accelerator);
    }

    private void ToggleDark()
    {
        DarkToggle.IsChecked = DarkToggle.IsChecked != true;
        OnDarkClick(DarkToggle, new RoutedEventArgs());
    }

    private void ToggleFullScreen()
    {
        AppWindow appWindow = GetAppWindow();
        _fullScreen = !_fullScreen;
        appWindow.SetPresenter(_fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
    }

    private void CloseCurrentTab()
    {
        if (Tabs.SelectedItem is TabViewItem tab)
        {
            CloseTab(tab);
        }
    }

    private void CloseTab(TabViewItem tab)
    {
        Tabs.TabItems.Remove(tab);
        _fileStamps.Remove(tab);
        _scanPrompted.Remove(tab);
        ScanBar.IsOpen = false;
        if (ReferenceEquals(_pendingChangeTab, tab))
        {
            _pendingChangeTab = null;
            FileChangeBar.IsOpen = false;
        }

        TeardownTab(tab);

        if (Tabs.TabItems.Count == 0)
        {
            EmptyState.Visibility = Visibility.Visible;
            OutlineTree.ItemsSource = null;
            _thumbnails.Clear();
            _sideDocument = null;
            _thumbHighlightPage = -1;
            ReleaseMlCaches();
        }

        UpdateStatus();
        UpdateWindowTitle();
    }

    /// <summary>
    /// 最后一个标签关闭后没有任何页面会用到 OCR/离线翻译引擎：释放约 300 MB 的 OCR 模型
    /// 与每个方向约 570 MB 的 ONNX 翻译 session。翻译若仍在跑，由服务内部延迟到结束再释放。
    /// </summary>
    private void ReleaseMlCaches()
    {
        App.Log("last tab closed: releasing ML engines");
        _translation?.ReleaseOffline();
        _ = Task.Run(() =>
        {
            OcrEngine.Shared.Release();
            // OCR 的模型权重是托管数组（Sdcb 的 Model.Dispose 是空实现），释放引用后
            // 不主动回收的话 LOH 会一直占着约 300 MB，看起来像没释放。
            TrimManagedMemory();
            App.Log($"ocr engine released loaded={OcrEngine.Shared.IsLoaded} " +
                $"managed={GC.GetTotalMemory(true) / 1024 / 1024}MB " +
                $"committed={GC.GetGCMemoryInfo().TotalCommittedBytes / 1024 / 1024}MB");
        });
    }

    private static void TrimManagedMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    private async Task<bool> EnsureXamlRootAsync()
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (RootLayout.XamlRoot is not null)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return RootLayout.XamlRoot is not null;
    }

    private async Task<string?> PromptPasswordAsync(string path)
    {
        if (!await EnsureXamlRootAsync())
        {
            App.Log("password dialog unavailable: XamlRoot missing");
            return null;
        }

        var passwordBox = new PasswordBox { PlaceholderText = "输入 PDF 密码" };
        AutomationProperties.SetAutomationId(passwordBox, "PasswordBox");
        var dialog = new ContentDialog
        {
            Title = "需要密码",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Path.GetFileName(path), Opacity = 0.7 },
                    passwordBox,
                },
            },
            PrimaryButtonText = "打开",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootLayout.XamlRoot,
        };

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? passwordBox.Password : null;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        if (!await EnsureXamlRootAsync())
        {
            App.Log($"dialog unavailable: {title} / {message}");
            return;
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "确定",
            XamlRoot = RootLayout.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private void ApplyTheme(string theme)
    {
        RootLayout.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        DarkToggle.IsChecked = _store.Settings.DarkReading;
        ThemeSystemItem.IsChecked = theme == "System";
        ThemeLightItem.IsChecked = theme == "Light";
        ThemeDarkItem.IsChecked = theme == "Dark";
        Cache64Item.IsChecked = _store.Settings.TileCacheMegabytes == 64;
        Cache128Item.IsChecked = _store.Settings.TileCacheMegabytes == 128;
        Cache256Item.IsChecked = _store.Settings.TileCacheMegabytes == 256;
    }

    private void ResizeWindow(double width, double height)
    {
        try
        {
            AppWindow appWindow = GetAppWindow();
            // 恢复的尺寸可能来自更大的显示器；超出当前工作区会把状态栏顶到屏幕外。
            RectInt32 workArea = DisplayArea
                .GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary)
                .WorkArea;
            int maxWidth = Math.Max(800, workArea.Width - 24);
            int maxHeight = Math.Max(600, workArea.Height - 24);
            int targetWidth = (int)Math.Clamp(width, 800, maxWidth);
            int targetHeight = (int)Math.Clamp(height, 600, maxHeight);
            appWindow.Resize(new SizeInt32(targetWidth, targetHeight));
            appWindow.Move(new PointInt32(
                workArea.X + Math.Max(0, (workArea.Width - targetWidth) / 2),
                workArea.Y + Math.Max(0, (workArea.Height - targetHeight) / 2)));
        }
        catch
        {
            // Keep the default window size.
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _cacheStatusTimer?.Stop();
        _fileWatchTimer?.Stop();
        _ocrIdleTimer?.Stop();
        foreach (object item in Tabs.TabItems)
        {
            if (item is TabViewItem tab)
            {
                TeardownTab(tab);
            }
        }

        try
        {
            AppWindow appWindow = GetAppWindow();
            _store.Settings.WindowWidth = appWindow.Size.Width;
            _store.Settings.WindowHeight = appWindow.Size.Height;
            _store.SaveSettings();
        }
        catch
        {
            // Settings are best-effort.
        }
    }
}

public sealed class OutlineItem
{
    public string Title { get; init; } = string.Empty;

    public int PageIndex { get; init; }

    public string? Uri { get; init; }

    public List<OutlineItem> Children { get; init; } = new();
}

public sealed partial class ThumbnailItem : ObservableObject
{
    private ImageSource? _image;
    private Brush? _cardBorderBrush;
    private Thickness _cardBorderThickness;

    public int PageIndex { get; init; }

    public string Label { get; init; } = string.Empty;

    public string SizeLabel { get; init; } = string.Empty;

    public bool Requested { get; set; }

    public ImageSource? Image
    {
        get => _image;
        set => SetProperty(ref _image, value);
    }

    public Brush? CardBorderBrush
    {
        get => _cardBorderBrush;
        private set => SetProperty(ref _cardBorderBrush, value);
    }

    public Thickness CardBorderThickness
    {
        get => _cardBorderThickness;
        private set => SetProperty(ref _cardBorderThickness, value);
    }

    public void SetCurrent(bool current)
    {
        CardBorderBrush = current
            ? new SolidColorBrush(ColorHelper.FromArgb(255, 0, 120, 212))
            : null;
        CardBorderThickness = current ? new Thickness(2) : new Thickness(0);
    }
}
