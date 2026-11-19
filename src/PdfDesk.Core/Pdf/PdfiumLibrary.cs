using PdfDesk.Interop;

namespace PdfDesk.Pdf;

internal static class PdfiumLibrary
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }

            var config = new FPDF_LIBRARY_CONFIG { version = 2 };
            PdfiumNative.InitLibraryWithConfig(ref config);
            _initialized = true;
        }
    }
}
