using System.Text.Json;
using PdfDesk.Translation;

namespace PdfDesk.Storage;

public sealed class ReadingPosition
{
    public double Zoom { get; set; } = 1.0;

    public int PageIndex { get; set; }

    public double ScrollOffset { get; set; }

    public int Rotation { get; set; }
}

public sealed class AppState
{
    public List<string> RecentFiles { get; set; } = new();

    public Dictionary<string, ReadingPosition> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "System";

    public bool DarkReading { get; set; }

    public int TileCacheMegabytes { get; set; } = 128;

    public double WindowWidth { get; set; } = 1280;

    public double WindowHeight { get; set; } = 860;

    // ===== 翻译 =====
    //
    // 新增字段一律带默认值：旧 settings.json 反序列化后仍可用，Normalize 再兜底 null/非法值。

    /// <summary>是否已同意把文字发送到官方云端端点（默认 false；首次翻译前明确询问）</summary>
    public bool TranslateConsentGiven { get; set; }

    /// <summary>翻译 API Key 的 DPAPI 密文（Base64）；明文绝不落盘</summary>
    public string TranslateApiKeyProtected { get; set; } = "";

    /// <summary>OpenAI 兼容接口地址；留空 = DeepSeek 官方端点；非法地址不回退</summary>
    public string TranslateBaseUrl { get; set; } = "";

    /// <summary>翻译模型名（官方会调整别名，所以放配置里而不是写死在请求代码里）</summary>
    public string TranslateModel { get; set; } = "deepseek-flash";

    /// <summary>目标语言；默认「自动」按原文判断中→英 / 英→中</summary>
    public string TranslateTargetLanguage { get; set; } = TranslationSettings.AutoTarget;

    /// <summary>翻译时优先使用本机离线模型（OPUS-MT 中↔英）；开启后绝不回退云端</summary>
    public bool PreferOfflineTranslation { get; set; }

    /// <summary>双语对照时翻页自动续译（会产生请求；首次开启需确认）</summary>
    public bool BilingualAutoTranslate { get; set; }

    /// <summary>双语自动续译的费用提示是否已确认过</summary>
    public bool BilingualCostConsentGiven { get; set; }

    // ===== 识别 =====

    /// <summary>识别模型档位：Tiny（内置）/ Medium（可选下载）</summary>
    public string OcrModelProfile { get; set; } = "Tiny";

    /// <summary>识别清晰度（150/200/300 DPI）；越界回 200</summary>
    public int OcrDpi { get; set; } = 200;

    /// <summary>打开疑似扫描件时提示「识别后才能搜索/翻译」</summary>
    public bool OcrPromptOnScan { get; set; } = true;

    /// <summary>整篇识别时跳过已有文字层的页（文字层可搜可译，不必 OCR）</summary>
    public bool OcrSkipTextPages { get; set; } = true;

    /// <summary>Medium 模型包的下载地址；留空 = 使用内置默认地址</summary>
    public string OcrMediumPackUrl { get; set; } = "";

    /// <summary>
    /// 补齐「配置里没有」的新字段并夹取非法值。所有加载路径都必须经过这里。
    /// </summary>
    internal void Normalize()
    {
        TranslateApiKeyProtected ??= "";
        TranslateBaseUrl = TranslateBaseUrl?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(TranslateModel))
        {
            TranslateModel = "deepseek-flash";
        }

        if (string.IsNullOrWhiteSpace(TranslateTargetLanguage))
        {
            TranslateTargetLanguage = TranslationSettings.AutoTarget;
        }

        OcrModelProfile = string.Equals(OcrModelProfile, "Medium", StringComparison.OrdinalIgnoreCase)
            ? "Medium"
            : "Tiny";

        if (OcrDpi is not (150 or 200 or 300))
        {
            OcrDpi = 200;
        }

        OcrMediumPackUrl = OcrMediumPackUrl?.Trim() ?? "";
    }
}

public sealed class AppStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _statePath;
    private readonly string _settingsPath;

    public AppStateStore(string? directory = null)
    {
        Directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PdfDesk");
        _statePath = Path.Combine(Directory, "state.json");
        _settingsPath = Path.Combine(Directory, "settings.json");
    }

    public string Directory { get; }

    public AppState State { get; private set; } = new();

    public AppSettings Settings { get; private set; } = new();

    public static AppStateStore Load(string? directory = null)
    {
        var store = new AppStateStore(directory);
        store.State = Read<AppState>(store._statePath) ?? new AppState();
        store.Settings = Read<AppSettings>(store._settingsPath) ?? new AppSettings();
        store.Settings.Normalize();
        return store;
    }

    public void AddRecent(string path)
    {
        string fullPath = Path.GetFullPath(path);
        State.RecentFiles.RemoveAll(p => string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase));
        State.RecentFiles.Insert(0, fullPath);
        if (State.RecentFiles.Count > 20)
        {
            State.RecentFiles.RemoveRange(20, State.RecentFiles.Count - 20);
        }

        SaveState();
    }

    public ReadingPosition? GetPosition(string path)
    {
        return State.Positions.TryGetValue(Path.GetFullPath(path), out ReadingPosition? position)
            ? position
            : null;
    }

    public void SetPosition(string path, ReadingPosition position)
    {
        State.Positions[Path.GetFullPath(path)] = position;
        SaveState();
    }

    public void SaveSettings()
    {
        Write(_settingsPath, Settings);
    }

    public void SaveState()
    {
        Write(_statePath, State);
    }

    private static T? Read<T>(string path)
        where T : class
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void Write<T>(string path, T value)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // Persistence failures must never take the reader down.
        }
    }
}
