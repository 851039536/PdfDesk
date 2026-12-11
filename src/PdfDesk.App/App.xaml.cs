using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using PdfDesk.Ml;
using PdfDesk.Storage;
using Windows.ApplicationModel.Activation;

namespace PdfDesk.App;

public partial class App : Application
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);

    public App()
    {
        InitializeComponent();
        // 识别缓存/模型与设置同根：%LOCALAPPDATA%\PdfDesk（测试可改到临时目录）
        OcrMediaPaths.Root = Store.Directory;
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Log("UnhandledException: " + e.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log("AppDomain.UnhandledException: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log("UnobservedTaskException: " + e.Exception);
            e.SetObserved();
        };
        Log("App constructed");
    }

    /// <summary>PDFDESK_DIAG=1 时把关键路径写进 startup.log；全局只在这里读环境变量。</summary>
    public static bool Diagnostics { get; } =
        Environment.GetEnvironmentVariable("PDFDESK_DIAG") == "1";

    public static void Log(string message)    {
        try
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PdfDesk");
            Directory.CreateDirectory(directory);
            File.AppendAllText(
                Path.Combine(directory, "startup.log"),
                $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n");
        }
        catch
        {
            // Diagnostics must never crash the app.
        }
    }

    public AppStateStore Store { get; } = AppStateStore.Load();

    public MainWindow? MainWindow { get; private set; }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        Log("OnLaunched");
        AppInstance instance = AppInstance.FindOrRegisterForKey("PdfDesk.Main");
        Log("AppInstance registered, isCurrent=" + instance.IsCurrent);
        if (!instance.IsCurrent)
        {
            RedirectToPrimary(instance);
            return;
        }

        instance.Activated += OnSecondInstanceActivated;

        try
        {
            RegisterApplicationRestart("--restore", 0);
        }
        catch
        {
            // Crash restart is best-effort.
        }

        MainWindow = new MainWindow(Store);
        Log("MainWindow created");
        MainWindow.Activate();
        Log("MainWindow activated");

        string[] arguments = Environment.GetCommandLineArgs();
        string? file = arguments.Any(a => a == "--restore")
            ? Store.State.RecentFiles.FirstOrDefault(File.Exists)
            : ExtractFileFromArguments(arguments);
        Log("initial file: " + (file ?? "<none>"));
        if (file is not null)
        {
            _ = OpenInitialFileAsync(MainWindow, file);
        }
    }

    private static async Task OpenInitialFileAsync(MainWindow window, string file)
    {
        try
        {
            Log("opening initial file");
            await window.OpenFileAsync(file);
            Log("initial file opened");
        }
        catch (Exception ex)
        {
            Log("initial open failed: " + ex);
        }
    }

    private static async void RedirectToPrimary(AppInstance instance)
    {
        try
        {
            AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            await instance.RedirectActivationToAsync(activation);
        }
        catch
        {
            // Fall through and exit; the primary instance keeps running.
        }
        finally
        {
            Environment.Exit(0);
        }
    }

    private void OnSecondInstanceActivated(object? sender, AppActivationArguments args)
    {
        MainWindow? window = MainWindow;
        if (window is null)
        {
            return;
        }

        window.DispatcherQueue.TryEnqueue(() =>
        {
            window.Activate();
            string? file = args.Data is ILaunchActivatedEventArgs launch
                ? ExtractFileFromArguments(launch.Arguments)
                : null;
            if (file is not null)
            {
                _ = window.OpenFileAsync(file);
            }
        });
    }

    private static string? ExtractFileFromArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return null;
        }

        foreach (string raw in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = raw.Trim('"');
            if (candidate.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? ExtractFileFromArguments(string[] arguments)
    {
        foreach (string raw in arguments.Skip(1))
        {
            string candidate = raw.Trim('"');
            if (candidate.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
