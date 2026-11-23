using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using PdfDesk.App.ViewModels;
using PdfDesk.App.Views;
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
    private readonly ObservableCollection<ThumbnailItem> _thumbnails = new();
    private bool _suppressZoomChanged;
    private bool _fullScreen;
    private bool _pageBoxFocused;

    public MainWindow(AppStateStore store)
    {
        _store = store;
        InitializeComponent();
        Title = "PdfDesk";
        ThumbList.ItemsSource = _thumbnails;

        ApplyTheme(store.Settings.Theme);
        ResizeWindow(store.Settings.WindowWidth, store.Settings.WindowHeight);
        BuildAccelerators();

        PageBox.GotFocus += (_, _) => _pageBoxFocused = true;
        PageBox.LostFocus += (_, _) => _pageBoxFocused = false;
        RootLayout.KeyDown += OnRootKeyDown;
        RootLayout.PreviewKeyDown += OnRootPreviewKeyDown;

        Closed += OnClosed;
    }

    private PdfTabView? ActiveView => Tabs.SelectedItem is TabViewItem { Content: PdfTabView view } ? view : null;

    private DocumentTabViewModel? ActiveDocument => ActiveView?.ViewModel;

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
                var viewModel = new DocumentTabViewModel(
                    Path.GetFullPath(path),
                    password,
                    _store,
                    _store.GetPosition(path));
                App.Log("document view model created");

                var view = new PdfTabView(viewModel);
                App.Log("pdf tab view created");
                view.SetDark(_store.Settings.DarkReading);
                viewModel.DarkReading = _store.Settings.DarkReading;
                view.ViewStateChanged += UpdateStatus;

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
                EmptyState.Visibility = Visibility.Collapsed;
                _store.AddRecent(path);
                RefreshSidePane(viewModel);
                UpdateStatus();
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

    private async void OnPageBoxKeyDown(object sender, KeyRoutedEventArgs e)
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

        await Task.CompletedTask;
        UpdateStatus();
    }

    private void OnOutlineItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is OutlineItem outline && outline.PageIndex >= 0)
        {
            ActiveView?.ScrollToPage(outline.PageIndex);
            UpdateStatus();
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
        view.ViewModel.RequestThumbnail(item.PageIndex, source => item.Image = source);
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

    private void RefreshSidePane(DocumentTabViewModel document)
    {
        try
        {
            OutlineTree.ItemsSource = document.Document.GetOutline().Select(ToOutlineItem).ToList();
        }
        catch
        {
            OutlineTree.ItemsSource = null;
        }

        _thumbnails.Clear();
        for (int i = 0; i < document.PageCount; i++)
        {
            PdfPageInfo page = document.Document.Pages[i];
            _thumbnails.Add(new ThumbnailItem
            {
                PageIndex = i,
                Label = page.Label ?? $"第 {i + 1} 页",
                SizeLabel = $"{page.DisplayWidthPoints:0} × {page.DisplayHeightPoints:0} pt",
            });
        }
    }

    private static OutlineItem ToOutlineItem(PdfOutlineNode node)
    {
        return new OutlineItem
        {
            Title = string.IsNullOrWhiteSpace(node.Title) ? "(无标题)" : node.Title,
            PageIndex = node.PageIndex,
            Children = node.Children.Select(ToOutlineItem).ToList(),
        };
    }

    private void UpdateStatus()
    {
        DocumentTabViewModel? document = ActiveDocument;
        if (document is null)
        {
            StatusText.Text = "就绪";
            PageCountText.Text = string.Empty;
            return;
        }

        if (!_pageBoxFocused)
        {
            PageBox.Text = (document.CurrentPage + 1).ToString(CultureInfo.InvariantCulture);
        }

        PageCountText.Text = $"/ {document.PageCount}";

        _suppressZoomChanged = true;
        ZoomBox.SelectedIndex = FindZoomPreset(document.Zoom);
        _suppressZoomChanged = false;

        StatusText.Text =
            $"第 {document.CurrentPage + 1} / {document.PageCount} 页 · {document.Zoom * 100:0}% · " +
            $"{document.Title} · 缓存 {document.Cache.Bytes / 1048576} MB";
    }

    private static int FindZoomPreset(double zoom)
    {
        if (Math.Abs(zoom - 1.0) < 0.01)
        {
            return 5;
        }

        double[] tags = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 4.0];
        for (int i = 0; i < tags.Length; i++)
        {
            if (Math.Abs(tags[i] - zoom) < 0.01)
            {
                return i + 2;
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
        AddAccelerator(VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleDark);
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control, () =>
        {
            if (!_pageBoxFocused)
            {
                ActiveView?.CopySelection();
            }
        });
        AddAccelerator(VirtualKey.Insert, VirtualKeyModifiers.Control, () =>
        {
            if (!_pageBoxFocused)
            {
                ActiveView?.CopySelection();
            }
        });
        AddAccelerator(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
    }

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Environment.GetEnvironmentVariable("PDFDESK_DIAG") == "1")
        {
            App.Log($"preview key {e.Key}");
        }

        OnRootKeyDown(sender, e);
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool control = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        if (e.Key != VirtualKey.C || !control)
        {
            return;
        }

        if (RootLayout.XamlRoot is not null
            && FocusManager.GetFocusedElement(RootLayout.XamlRoot) is TextBox)
        {
            return;
        }

        ActiveView?.CopySelection();
        e.Handled = true;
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
        IntPtr handle = WindowNative.GetWindowHandle(this);
        AppWindow appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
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
        if (tab.Content is PdfTabView view)
        {
            view.SavePosition();
            view.Close();
            view.ViewModel.Dispose();
        }

        if (Tabs.TabItems.Count == 0)
        {
            EmptyState.Visibility = Visibility.Visible;
            OutlineTree.ItemsSource = null;
            _thumbnails.Clear();
        }

        UpdateStatus();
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
            IntPtr handle = WindowNative.GetWindowHandle(this);
            AppWindow appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
            appWindow.Resize(new SizeInt32(
                (int)Math.Clamp(width, 800, 5000),
                (int)Math.Clamp(height, 600, 3500)));
        }
        catch
        {
            // Keep the default window size.
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        foreach (object item in Tabs.TabItems)
        {
            if (item is TabViewItem { Content: PdfTabView view })
            {
                view.SavePosition();
                view.Close();
                view.ViewModel.Dispose();
            }
        }

        try
        {
            IntPtr handle = WindowNative.GetWindowHandle(this);
            AppWindow appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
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

    public List<OutlineItem> Children { get; init; } = new();
}

public sealed partial class ThumbnailItem : ObservableObject
{
    private ImageSource? _image;

    public int PageIndex { get; init; }

    public string Label { get; init; } = string.Empty;

    public string SizeLabel { get; init; } = string.Empty;

    public bool Requested { get; set; }

    public ImageSource? Image
    {
        get => _image;
        set => SetProperty(ref _image, value);
    }
}
