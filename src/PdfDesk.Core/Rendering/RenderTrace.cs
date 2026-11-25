namespace PdfDesk.Rendering;

/// <summary>Temporary render tracing. Enabled with PDFDESK_TRACE=1.</summary>
internal static class RenderTrace
{
    private static readonly bool _enabled =
        Environment.GetEnvironmentVariable("PDFDESK_TRACE") == "1";

    private static readonly object _gate = new();

    public static bool Enabled => _enabled;

    public static void Write(string message)
    {
        if (!_enabled)
        {
            return;
        }

        try
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PdfDesk");
            Directory.CreateDirectory(directory);
            lock (_gate)
            {
                File.AppendAllText(
                    Path.Combine(directory, "render-trace.log"),
                    $"[{DateTime.Now:HH:mm:ss.fff}] t{Environment.CurrentManagedThreadId} {message}\n");
            }
        }
        catch
        {
            // Tracing must never throw.
        }
    }
}
