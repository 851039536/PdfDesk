using System.Runtime.InteropServices;
using PdfDesk.Interop;

namespace PdfDesk.Pdf;

public sealed class PdfDocument : IDisposable
{
    private readonly PdfFileAccess _file;
    private readonly IntPtr _handle;
    private readonly int _ownerThreadId;
    private PdfPageInfo[] _pages;
    private int _loadedPageInfoCount;
    private bool _disposed;

    private PdfDocument(string path, string? password, bool deferPageInfos)
    {
        PdfiumLibrary.EnsureInitialized();
        Path = path;
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _file = new PdfFileAccess(path);

        try
        {
            lock (PdfiumGate.Sync)
            {
                _handle = PdfiumNative.LoadCustomDocument(ref _file.Access, password);
                if (_handle == IntPtr.Zero)
                {
                    throw new PdfiumException((PdfError)PdfiumNative.GetLastError(), path);
                }

                Rendering.RenderTrace.Write("open: handle ok");
                PageCount = PdfiumNative.GetPageCount(_handle);
                Permissions = PdfiumNative.GetDocPermissions(_handle);
                SecurityHandlerRevision = PdfiumNative.GetSecurityHandlerRevision(_handle);
                Rendering.RenderTrace.Write($"open: count={PageCount}");

                // 先用第 1 页的尺寸填占位，延迟模式下调用方再分块补齐。
                // （绝大多数 PDF 每页同尺寸，占位不会让布局在补齐时跳动。）
                PdfPageInfo prototype = PageCount > 0 ? ReadPageInfo(0) : new PdfPageInfo(0, 612, 792, 0, null);
                Rendering.RenderTrace.Write("open: page0 info");
                _pages = new PdfPageInfo[PageCount];
                for (int i = 0; i < PageCount; i++)
                {
                    _pages[i] = i == 0
                        ? prototype
                        : new PdfPageInfo(i, prototype.WidthPoints, prototype.HeightPoints, prototype.Rotation, null);
                }

                _loadedPageInfoCount = PageCount > 0 ? 1 : 0;
                if (!deferPageInfos)
                {
                    LoadAllPageInfos();
                    Rendering.RenderTrace.Write("open: all page infos");
                }

                Metadata = ReadMetadata();
                Rendering.RenderTrace.Write($"doc opened pages={PageCount} defer={deferPageInfos}");
            }
        }
        catch
        {
            if (_handle != IntPtr.Zero)
            {
                lock (PdfiumGate.Sync)
                {
                    PdfiumNative.CloseDocument(_handle);
                }
            }

            _file.Dispose();
            throw;
        }
    }

    public static PdfDocument Open(string path, string? password = null)
    {
        return new PdfDocument(path, password, deferPageInfos: false);
    }

    /// <summary>
    /// Opens the header only (page count, metadata, first page size). The caller must
    /// finish with <see cref="LoadPageInfos"/> on the same thread — used by the UI to
    /// keep large documents responsive while page boxes are read in chunks.
    /// </summary>
    public static PdfDocument OpenLazy(string path, string? password = null)
    {
        return new PdfDocument(path, password, deferPageInfos: true);
    }

    public bool PageInfosComplete => _loadedPageInfoCount >= PageCount;

    public int LoadedPageInfoCount => _loadedPageInfoCount;

    /// <summary>Reads up to <paramref name="count"/> page infos. Returns how many were loaded.</summary>
    public int LoadPageInfos(int count)
    {
        EnsureOwnerThread();
        ThrowIfDisposed();

        int loaded = 0;
        lock (PdfiumGate.Sync)
        {
            while (loaded < count && _loadedPageInfoCount < PageCount)
            {
                _pages[_loadedPageInfoCount] = ReadPageInfo(_loadedPageInfoCount);
                _loadedPageInfoCount++;
                loaded++;
            }
        }

        return loaded;
    }

    public void LoadAllPageInfos()
    {
        while (LoadPageInfos(256) > 0)
        {
        }
    }

    public string Path { get; }

    public int PageCount { get; }

    public uint Permissions { get; }

    public int SecurityHandlerRevision { get; }

    public bool IsEncrypted => SecurityHandlerRevision >= 0;

    public IReadOnlyList<PdfPageInfo> Pages => _pages;

    public PdfMetadata Metadata { get; }

    internal IntPtr DocumentHandle => _handle;

    /// <summary>True once the native document handle has been closed.</summary>
    internal bool IsDisposed => _disposed;

    internal bool IsOwnerThread => Environment.CurrentManagedThreadId == _ownerThreadId;

    public IReadOnlyList<PdfOutlineNode> GetOutline()
    {
        EnsureOwnerThread();
        ThrowIfDisposed();

        var result = new List<PdfOutlineNode>();
        lock (PdfiumGate.Sync)
        {
            IntPtr child = PdfiumNative.BookmarkGetFirstChild(_handle, IntPtr.Zero);
            while (child != IntPtr.Zero)
            {
                result.Add(CreateOutlineNode(child));
                child = PdfiumNative.BookmarkGetNextSibling(_handle, child);
            }
        }

        return result;
    }

    public PdfTextPage CreateTextPage(int pageIndex)
    {
        EnsureOwnerThread();
        ThrowIfDisposed();

        lock (PdfiumGate.Sync)
        {
            IntPtr page = PdfiumNative.LoadPage(_handle, pageIndex);
            if (page == IntPtr.Zero)
            {
                throw new PdfiumException(PdfError.Page, Path);
            }

            IntPtr text = PdfiumNative.TextLoadPage(page);
            if (text == IntPtr.Zero)
            {
                PdfiumNative.ClosePage(page);
                throw new PdfiumException(PdfError.Page, Path);
            }

            return new PdfTextPage(this, page, text);
        }
    }

    internal IntPtr LoadPageHandle(int pageIndex)
    {
        EnsureOwnerThread();
        ThrowIfDisposed();
        lock (PdfiumGate.Sync)
        {
            Rendering.RenderTrace.Write($"loadpagehandle p{pageIndex}");
            return PdfiumNative.LoadPage(_handle, pageIndex);
        }
    }

    internal static void ClosePageHandle(IntPtr page)
    {
        if (page != IntPtr.Zero)
        {
            lock (PdfiumGate.Sync)
            {
                PdfiumNative.ClosePage(page);
            }
        }
    }

    internal void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException("PdfDocument instances are thread-affine; open one per worker.");
        }
    }

    private PdfOutlineNode CreateOutlineNode(IntPtr bookmark)
    {
        string title = ReadText(bookmark, PdfiumNative.BookmarkGetTitle) ?? string.Empty;

        int pageIndex = -1;
        string? uri = null;

        IntPtr dest = PdfiumNative.BookmarkGetDest(_handle, bookmark);
        if (dest != IntPtr.Zero)
        {
            pageIndex = PdfiumNative.DestGetPageIndex(_handle, dest);
        }
        else
        {
            IntPtr action = PdfiumNative.BookmarkGetAction(bookmark);
            if (action != IntPtr.Zero && PdfiumNative.ActionGetType(action) == 3)
            {
                uri = ReadUtf8(document: _handle, action);
            }
        }

        var children = new List<PdfOutlineNode>();
        IntPtr child = PdfiumNative.BookmarkGetFirstChild(_handle, bookmark);
        while (child != IntPtr.Zero)
        {
            children.Add(CreateOutlineNode(child));
            child = PdfiumNative.BookmarkGetNextSibling(_handle, child);
        }

        return new PdfOutlineNode(title, pageIndex, uri, children);
    }

    private PdfPageInfo ReadPageInfo(int index)
    {
        Rendering.RenderTrace.Write($"readpageinfo p{index}");
        if (PdfiumNative.GetPageSizeByIndexF(_handle, index, out FS_SIZEF size) == 0)
        {
            size.width = 612f;
            size.height = 792f;
        }

        int rotation = 0;
        IntPtr page = PdfiumNative.LoadPage(_handle, index);
        if (page != IntPtr.Zero)
        {
            rotation = PdfiumNative.PageGetRotation(page) & 3;
            PdfiumNative.ClosePage(page);
        }

        return new PdfPageInfo(index, size.width, size.height, rotation, ReadPageLabel(index));
    }

    private string? ReadPageLabel(int index)
    {
        return ReadText(() => PdfiumNative.GetPageLabel(_handle, index, IntPtr.Zero, 0),
            (buffer, length) => PdfiumNative.GetPageLabel(_handle, index, buffer, length));
    }

    private PdfMetadata ReadMetadata()
    {
        return new PdfMetadata(
            ReadMeta("Title"),
            ReadMeta("Author"),
            ReadMeta("Subject"),
            ReadMeta("Creator"),
            ReadMeta("Producer"));
    }

    private string? ReadMeta(string tag)
    {
        return ReadText(() => PdfiumNative.GetMetaText(_handle, tag, IntPtr.Zero, 0),
            (buffer, length) => PdfiumNative.GetMetaText(_handle, tag, buffer, length));
    }

    private static string? ReadText(Func<uint> getLength, Func<IntPtr, uint, uint> write)
    {
        uint required = getLength();
        if (required <= 2 || required > 1 << 20)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            uint written = write(buffer, required);
            if (written <= 2)
            {
                return null;
            }

            string? value = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? ReadText(IntPtr handle, Func<IntPtr, IntPtr, uint, uint> getter)
    {
        uint required = getter(handle, IntPtr.Zero, 0);
        if (required <= 2 || required > 1 << 20)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            uint written = getter(handle, buffer, required);
            return written <= 2 ? null : Marshal.PtrToStringUni(buffer)?.Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? ReadUtf8(IntPtr document, IntPtr action)
    {
        uint required = PdfiumNative.ActionGetUriPath(document, action, IntPtr.Zero, 0);
        if (required <= 1 || required > 1 << 20)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            uint written = PdfiumNative.ActionGetUriPath(document, action, buffer, required);
            return written <= 1 ? null : Marshal.PtrToStringUTF8(buffer)?.Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Link annotations of a page, in enumeration order (bottom of the z-order first).
    /// Read-only API: opening the page does not modify the document.
    /// </summary>
    public IReadOnlyList<PdfLink> GetLinks(int pageIndex)
    {
        EnsureOwnerThread();
        ThrowIfDisposed();

        var links = new List<PdfLink>();
        if ((uint)pageIndex >= (uint)PageCount)
        {
            return links;
        }

        lock (PdfiumGate.Sync)
        {
            CollectLinks(pageIndex, links);
        }

        return links;
    }

    private void CollectLinks(int pageIndex, List<PdfLink> links)
    {
        IntPtr page = LoadPageHandle(pageIndex);
        if (page == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int startPos = 0;
            while (PdfiumNative.LinkEnumerate(page, ref startPos, out IntPtr link) != 0 && link != IntPtr.Zero)
            {
                if (PdfiumNative.LinkGetAnnotRect(link, out FS_RECTF rect) == 0)
                {
                    continue;
                }

                int destinationPage = -1;
                double destinationY = 0;
                string? uri = null;

                IntPtr dest = PdfiumNative.LinkGetDest(_handle, link);
                if (dest != IntPtr.Zero)
                {
                    destinationPage = PdfiumNative.DestGetPageIndex(_handle, dest);
                    destinationY = ReadDestY(dest);
                }
                else
                {
                    IntPtr action = PdfiumNative.LinkGetAction(link);
                    if (action != IntPtr.Zero)
                    {
                        uint actionType = PdfiumNative.ActionGetType(action);
                        if (actionType == 3)
                        {
                            uri = ReadUtf8(_handle, action);
                        }
                        else if (actionType == 1)
                        {
                            // GoTo action: the destination lives inside the action.
                            IntPtr actionDest = PdfiumNative.ActionGetDest(_handle, action);
                            if (actionDest != IntPtr.Zero)
                            {
                                destinationPage = PdfiumNative.DestGetPageIndex(_handle, actionDest);
                                destinationY = ReadDestY(actionDest);
                            }
                        }
                    }
                }

                var pdfLink = new PdfLink(
                    Math.Min(rect.left, rect.right),
                    Math.Min(rect.bottom, rect.top),
                    Math.Max(rect.left, rect.right),
                    Math.Max(rect.bottom, rect.top),
                    destinationPage,
                    destinationY,
                    uri);

                if (pdfLink.HasArea)
                {
                    links.Add(pdfLink);
                }
            }
        }
        finally
        {
            ClosePageHandle(page);
        }
    }

    /// <summary>Y coordinate of a destination in page space, or 0 when it only names a page.</summary>
    private static double ReadDestY(IntPtr dest)
    {
        if (PdfiumNative.DestGetLocationInPage(dest, out _, out int hasY, out _, out _, out float y, out _) == 0)
        {
            return 0;
        }

        return hasY != 0 ? y : 0;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (PdfiumGate.Sync)
        {
            PdfiumNative.CloseDocument(_handle);
        }

        _file.Dispose();
    }
}
