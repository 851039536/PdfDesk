using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfDesk.App.Services;
using PdfDesk.Ml;
using PdfDesk.Ml.Ocr;
using PdfDesk.Storage;
using PdfDesk.Translation;

namespace PdfDesk.App.Views;

/// <summary>
/// 翻译与识别设置。保存时只做同步校验（Key 加密、URL 解析），下载走后台并在关闭时取消。
/// </summary>
public sealed partial class TranslationSettingsDialog : ContentDialog
{
    private readonly TranslationService _service;
    private CancellationTokenSource? _downloadCts;

    public TranslationSettingsDialog(TranslationService service)
    {
        _service = service;
        InitializeComponent();
        LoadFromSettings();
        PrimaryButtonClick += OnSaveClick;
        Closed += (_, _) => _downloadCts?.Cancel();
    }

    private void LoadFromSettings()
    {
        TranslationSettings settings = _service.CurrentSettings();
        AppSettings raw = _service.Settings;
        EngineBox.SelectedIndex = settings.PreferOffline ? 1 : 0;
        BaseUrlBox.Text = settings.BaseUrl;
        ModelBox.Text = settings.Model;
        TargetBox.Text = settings.TargetLanguage;
        ConsentBox.IsChecked = settings.ConsentGiven;
        KeyBox.PlaceholderText = settings.ApiKey.Length > 0
            ? $"已保存 {_service.ApiKeyMask}；留空表示不修改"
            : "填 API Key（官方端点必填）";

        OcrProfileBox.SelectedIndex = string.Equals(raw.OcrModelProfile, "Medium", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        OcrDpiBox.SelectedIndex = raw.OcrDpi switch
        {
            150 => 0,
            300 => 2,
            _ => 1,
        };
        OcrPromptBox.IsChecked = raw.OcrPromptOnScan;
        OcrSkipTextBox.IsChecked = raw.OcrSkipTextPages;

        UpdateOfflineStatus();
        UpdateOcrStatus();
    }

    private void UpdateOcrStatus()
    {
        OcrStatusText.Text = OcrEngine.Shared.IsLoaded
            ? "识别模型已加载（空闲 5 分钟后自动释放，也可手动释放）。"
            : "识别模型未加载：首次识别时加载（Tiny 约数百毫秒）。";

        bool mediumSelected = OcrProfileBox.SelectedIndex == 1;
        bool mediumInstalled = File.Exists(Path.Combine(OcrMediaPaths.MediumModelDirectory, "detection.onnx"));
        if (mediumSelected && !mediumInstalled)
        {
            OcrStatusText.Text += " Medium 模型尚未下载；当前选择会在识别时报错，可先切回 Tiny。";
        }
    }

    private void OnReleaseOcrClick(object sender, RoutedEventArgs e)
    {
        OcrEngine.Shared.Release();
        UpdateOcrStatus();
    }

    private void UpdateOfflineStatus()
    {
        bool installed = _service.IsOfflinePackInstalled;
        OfflineStatusText.Text = installed
            ? "已安装：中↔英两个方向都可离线翻译。"
            : $"未安装：启用离线模式前需下载约 {_service.OfflinePackBytes / (1024 * 1024)} MB 模型（只下一次）。";
        DownloadOfflineButton.IsEnabled = !installed;
        DeleteOfflineButton.IsEnabled = installed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnSaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        bool offline = EngineBox.SelectedIndex == 1;
        string baseUrl = BaseUrlBox.Text.Trim();
        ErrorText.Visibility = Visibility.Collapsed;

        if (offline && !_service.IsOfflinePackInstalled)
        {
            args.Cancel = true;
            ShowError("离线模式需要先下载离线翻译包（约 345 MB），或改回云端/本机接口。");
            return;
        }

        if (!offline
            && TranslateClient.TryResolveEndpoint(baseUrl, out _)
            && !TranslateClient.IsCustomEndpoint(baseUrl)
            && string.IsNullOrEmpty(KeyBox.Password)
            && !_service.HasApiKey)
        {
            // 官方端点必须能解密到 Key；这里直接拦下，避免保存一个必然失败的配置
            args.Cancel = true;
            ShowError("官方端点需要 API Key：请填写后保存，或把接口地址改成自己的本机服务。");
            return;
        }

        try
        {
            if (!string.IsNullOrEmpty(KeyBox.Password))
            {
                _service.SetApiKey(KeyBox.Password);
            }
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            ShowError("API Key 保存失败：" + ex.Message);
            return;
        }

        string target = TargetBox.Text?.Trim() ?? "";
        string profile = (OcrProfileBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Tiny";
        int dpi = int.TryParse((OcrDpiBox.SelectedItem as ComboBoxItem)?.Tag as string, out int parsedDpi)
            ? parsedDpi
            : 200;

        _service.UpdateSettings(settings =>
        {
            settings.PreferOfflineTranslation = offline;
            settings.TranslateBaseUrl = baseUrl;
            settings.TranslateModel = ModelBox.Text.Trim();
            settings.TranslateTargetLanguage = string.IsNullOrWhiteSpace(target)
                ? TranslationSettings.AutoTarget
                : target;
            settings.TranslateConsentGiven = ConsentBox.IsChecked == true;

            settings.OcrModelProfile = profile;
            settings.OcrDpi = dpi;
            settings.OcrPromptOnScan = OcrPromptBox.IsChecked == true;
            settings.OcrSkipTextPages = OcrSkipTextBox.IsChecked == true;
        });
    }

    private async void OnDownloadOfflineClick(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null)
        {
            return;
        }

        _downloadCts = new CancellationTokenSource();
        CancellationToken token = _downloadCts.Token;
        DownloadOfflineButton.IsEnabled = false;
        DeleteOfflineButton.IsEnabled = false;
        OfflineProgress.Visibility = Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;

        var progress = new Progress<double>(value =>
        {
            OfflineProgress.Value = value * 100;
            OfflineStatusText.Text = $"下载中… {value:P0}（失败可重试，已完成的文件会跳过）";
        });

        try
        {
            await _service.DownloadOfflinePackAsync(progress, token);
            OfflineStatusText.Text = "下载完成，离线翻译已就绪。";
        }
        catch (OperationCanceledException)
        {
            OfflineStatusText.Text = "下载已取消，已完成的文件保留。";
        }
        catch (Exception ex)
        {
            App.Log("offline pack download failed: " + ex);
            ShowError(ex.Message);
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            OfflineProgress.Visibility = Visibility.Collapsed;
            UpdateOfflineStatus();
        }
    }

    private void OnDeleteOfflineClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _service.DeleteOfflinePack();
            OfflineStatusText.Text = "离线包已删除。";
        }
        catch (Exception ex)
        {
            App.Log("offline pack delete failed: " + ex);
            ShowError("删除失败（可能正被占用）：" + ex.Message);
        }

        UpdateOfflineStatus();
    }
}
