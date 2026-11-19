using System.Text.Json;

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
