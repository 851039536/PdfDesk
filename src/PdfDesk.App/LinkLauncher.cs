using Windows.System;

namespace PdfDesk.App;

/// <summary>Opens external link targets (URI actions in PDFs or outline entries).</summary>
internal static class LinkLauncher
{
    public static void Open(string? uriText)
    {
        if (string.IsNullOrWhiteSpace(uriText))
        {
            return;
        }

        if (!Uri.TryCreate(uriText, UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        // Only hand off schemes a PDF is allowed to carry; never let a document
        // launch arbitrary local handlers.
        if (uri.Scheme is not ("http" or "https" or "mailto" or "file"))
        {
            return;
        }

        try
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
        catch
        {
            // Opening an external browser is best-effort.
        }
    }
}
