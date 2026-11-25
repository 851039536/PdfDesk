using System.Runtime.InteropServices;
using System.Text;
using PdfDesk.Interop;

namespace PdfDesk.Pdf;

/// <summary>Character box in PDF page coordinates (origin bottom-left, y increases upward).</summary>
public readonly record struct PdfCharBox(int Index, double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;

    public double Height => Top - Bottom;

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct PdfTextMatch(int CharIndex, int CharCount);

public sealed class PdfTextPage : IDisposable
{
    private readonly PdfDocument _document;
    private readonly IntPtr _page;
    private readonly IntPtr _text;
    private bool _disposed;

    internal PdfTextPage(PdfDocument document, IntPtr page, IntPtr text)
    {
        _document = document;
        _page = page;
        _text = text;
        CharCount = PdfiumNative.TextCountChars(text);
    }

    public int CharCount { get; }

    public string GetText()
    {
        return GetText(0, CharCount);
    }

    public unsafe string GetText(int startIndex, int count)
    {
        ThrowIfDisposed();
        if (count <= 0)
        {
            return string.Empty;
        }

        int bufferChars = count + 1;
        IntPtr buffer = Marshal.AllocHGlobal(bufferChars * sizeof(char));
        try
        {
            int written;
            lock (PdfiumGate.Sync)
            {
                written = PdfiumNative.TextGetText(_text, startIndex, count, buffer);
            }

            if (written <= 0)
            {
                return string.Empty;
            }

            // PDFium may include the terminating NUL in the reported length.
            var span = new ReadOnlySpan<char>((void*)buffer, Math.Min(written, bufferChars));
            int nul = span.IndexOf('\0');
            if (nul >= 0)
            {
                span = span[..nul];
            }

            return new string(span);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public char GetChar(int index)
    {
        ThrowIfDisposed();
        if ((uint)index >= (uint)CharCount)
        {
            return '\0';
        }

        lock (PdfiumGate.Sync)
        {
            return (char)PdfiumNative.TextGetUnicode(_text, index);
        }
    }

    public PdfCharBox GetCharBox(int index)
    {
        ThrowIfDisposed();
        if ((uint)index >= (uint)CharCount)
        {
            return default;
        }

        lock (PdfiumGate.Sync)
        {
            if (PdfiumNative.TextGetCharBox(_text, index, out double left, out double right, out double bottom, out double top) == 0)
            {
                return default;
            }

            return new PdfCharBox(index, left, bottom, right, top);
        }
    }

    public int GetCharIndexAt(double pageX, double pageY, double tolerance = 4)
    {
        ThrowIfDisposed();
        lock (PdfiumGate.Sync)
        {
            return PdfiumNative.TextGetCharIndexAtPos(_text, pageX, pageY, tolerance, tolerance);
        }
    }

    public unsafe string GetBoundedText(double left, double top, double right, double bottom)
    {
        ThrowIfDisposed();
        int required;
        lock (PdfiumGate.Sync)
        {
            required = PdfiumNative.TextGetBoundedText(_text, left, top, right, bottom, IntPtr.Zero, 0);
        }

        if (required <= 0)
        {
            return string.Empty;
        }

        IntPtr buffer = Marshal.AllocHGlobal((required + 1) * sizeof(char));
        try
        {
            int written;
            lock (PdfiumGate.Sync)
            {
                written = PdfiumNative.TextGetBoundedText(_text, left, top, right, bottom, buffer, required + 1);
            }

            if (written <= 0)
            {
                return string.Empty;
            }

            var span = new ReadOnlySpan<char>((void*)buffer, written);
            int nul = span.IndexOf('\0');
            if (nul >= 0)
            {
                span = span[..nul];
            }

            return new string(span);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public unsafe IReadOnlyList<PdfTextMatch> Find(string query, bool matchCase = false, bool wholeWord = false, int limit = 5000)
    {
        ThrowIfDisposed();
        var matches = new List<PdfTextMatch>();
        if (string.IsNullOrEmpty(query))
        {
            return matches;
        }

        byte[] pattern = Encoding.Unicode.GetBytes(query + "\0");
        uint flags = 0;
        if (matchCase)
        {
            flags |= PdfiumNative.SearchMatchCase;
        }

        if (wholeWord)
        {
            flags |= PdfiumNative.SearchMatchWholeWord;
        }

        fixed (byte* patternPtr = pattern)
        {
            lock (PdfiumGate.Sync)
            {
                IntPtr handle = PdfiumNative.TextFindStart(_text, (IntPtr)patternPtr, flags, 0);
                if (handle == IntPtr.Zero)
                {
                    return matches;
                }

                try
                {
                    while (PdfiumNative.TextFindNext(handle) != 0)
                    {
                        matches.Add(new PdfTextMatch(
                            PdfiumNative.TextGetSchResultIndex(handle),
                            PdfiumNative.TextGetSchCount(handle)));

                        if (matches.Count >= limit)
                        {
                            break;
                        }
                    }
                }
                finally
                {
                    PdfiumNative.TextFindClose(handle);
                }
            }
        }

        return matches;
    }

    public bool IsOwnerThread => _document.IsOwnerThread;

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_document.IsDisposed)
        {
            // 文档已关闭：此时 _page/_text 指向已释放的原生内存，任何调用都是 UAF。
            throw new ObjectDisposedException(nameof(PdfTextPage), "The owning document has been closed.");
        }

        _document.EnsureOwnerThread();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_document.IsDisposed)
        {
            // 页/文本句柄随文档一起失效，再交给 PDFium 就是重复释放。
            return;
        }

        lock (PdfiumGate.Sync)
        {
            PdfiumNative.TextClosePage(_text);
        }

        PdfDocument.ClosePageHandle(_page);
    }
}
