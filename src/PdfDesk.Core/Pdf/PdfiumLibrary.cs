using PdfDesk.Interop;

namespace PdfDesk.Pdf;

internal static class PdfiumLibrary
{
    private static volatile bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        // 与所有 PDFium 调用共用同一把锁：初始化不能和别处的调用并行。
        lock (PdfiumGate.Sync)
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
