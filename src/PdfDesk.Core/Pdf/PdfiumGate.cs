namespace PdfDesk.Pdf;

/// <summary>
/// Serializes every PDFium call in the process.
///
/// PDFium documents are thread-affine, but the library also keeps process-wide
/// state (cross-reference/object parsing caches, font cache, allocator checks).
/// Entering it from two threads at once corrupted that state and made
/// <c>FPDF_LoadPage</c> fail its internal CHECK, which terminates the process
/// with 0xc0000409 (FAST_FAIL_FATAL_APP_EXIT) without a managed exception.
///
/// The reader naturally has several PDFium users at once: the render worker,
/// the thumbnail thread, and the UI thread (page infos, text, links). Each owns
/// its own <see cref="PdfDocument"/>, so the lock is the only thing keeping them
/// out of the library concurrently.
/// </summary>
internal static class PdfiumGate
{
    /// <summary>Monitor guarding all PDFium entry points. Reentrant per thread.</summary>
    public static readonly object Sync = new();
}
