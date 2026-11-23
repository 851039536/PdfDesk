using System.Runtime.InteropServices;

namespace PdfDesk.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct FS_MATRIX
{
    public float a;
    public float b;
    public float c;
    public float d;
    public float e;
    public float f;

    public FS_MATRIX(float a, float b, float c, float d, float e, float f)
    {
        this.a = a;
        this.b = b;
        this.c = c;
        this.d = d;
        this.e = e;
        this.f = f;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct FS_RECTF
{
    public float left;
    public float top;
    public float right;
    public float bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FS_SIZEF
{
    public float width;
    public float height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FPDF_LIBRARY_CONFIG
{
    public int version;
    public IntPtr m_pUserFontPaths;
    public IntPtr m_pIsolate;
    public uint m_v8EmbedderSlot;
    public IntPtr m_pPlatform;
    public int m_RendererType;
    public int m_FontLibraryType;
    public int m_BrotliEnabled;
    public int m_IsolatePerDocument;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int FPDF_GetBlockDelegate(IntPtr param, uint position, IntPtr buffer, uint size);

[StructLayout(LayoutKind.Sequential)]
internal struct FPDF_FILEACCESS
{
    public uint m_FileLen;
    public IntPtr m_GetBlock;
    public IntPtr m_Param;
}

internal static unsafe partial class PdfiumNative
{
    private const string Dll = "pdfium.dll";

    internal const int FPDF_ERR_SUCCESS = 0;
    internal const int FPDF_ERR_UNKNOWN = 1;
    internal const int FPDF_ERR_FILE = 2;
    internal const int FPDF_ERR_FORMAT = 3;
    internal const int FPDF_ERR_PASSWORD = 4;
    internal const int FPDF_ERR_SECURITY = 5;
    internal const int FPDF_ERR_PAGE = 6;

    internal const int FPDFBitmap_BGRx = 3;
    internal const int FPDFBitmap_BGRA = 4;

    internal const int RenderAnnot = 0x01;
    internal const int RenderLimitedImageCache = 0x200;

    internal const uint SearchMatchCase = 0x00000001;
    internal const uint SearchMatchWholeWord = 0x00000002;

    [LibraryImport(Dll, EntryPoint = "FPDF_InitLibraryWithConfig")]
    internal static partial void InitLibraryWithConfig(ref FPDF_LIBRARY_CONFIG config);

    [LibraryImport(Dll, EntryPoint = "FPDF_DestroyLibrary")]
    internal static partial void DestroyLibrary();

    [LibraryImport(Dll, EntryPoint = "FPDF_GetLastError")]
    internal static partial uint GetLastError();

    [LibraryImport(Dll, EntryPoint = "FPDF_LoadCustomDocument", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr LoadCustomDocument(ref FPDF_FILEACCESS fileAccess, string? password);

    [LibraryImport(Dll, EntryPoint = "FPDF_CloseDocument")]
    internal static partial void CloseDocument(IntPtr document);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetPageCount")]
    internal static partial int GetPageCount(IntPtr document);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetPageSizeByIndexF")]
    internal static partial int GetPageSizeByIndexF(IntPtr document, int pageIndex, out FS_SIZEF size);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetPageLabel")]
    internal static partial uint GetPageLabel(IntPtr document, int pageIndex, IntPtr buffer, uint buflen);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetMetaText", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial uint GetMetaText(IntPtr document, string tag, IntPtr buffer, uint buflen);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetDocPermissions")]
    internal static partial uint GetDocPermissions(IntPtr document);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetSecurityHandlerRevision")]
    internal static partial int GetSecurityHandlerRevision(IntPtr document);

    [LibraryImport(Dll, EntryPoint = "FPDF_LoadPage")]
    internal static partial IntPtr LoadPage(IntPtr document, int pageIndex);

    [LibraryImport(Dll, EntryPoint = "FPDF_ClosePage")]
    internal static partial void ClosePage(IntPtr page);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetPageWidthF")]
    internal static partial float GetPageWidthF(IntPtr page);

    [LibraryImport(Dll, EntryPoint = "FPDF_GetPageHeightF")]
    internal static partial float GetPageHeightF(IntPtr page);

    [LibraryImport(Dll, EntryPoint = "FPDFPage_GetRotation")]
    internal static partial int PageGetRotation(IntPtr page);

    [LibraryImport(Dll, EntryPoint = "FPDFBitmap_CreateEx")]
    internal static partial IntPtr BitmapCreateEx(int width, int height, int format, IntPtr firstScan, int stride);

    [LibraryImport(Dll, EntryPoint = "FPDFBitmap_FillRect")]
    internal static partial int BitmapFillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Dll, EntryPoint = "FPDFBitmap_Destroy")]
    internal static partial void BitmapDestroy(IntPtr bitmap);

    [LibraryImport(Dll, EntryPoint = "FPDF_RenderPageBitmapWithMatrix")]
    internal static partial int RenderPageBitmapWithMatrix(IntPtr bitmap, IntPtr page, ref FS_MATRIX matrix, in FS_RECTF clipping, int flags);

    [LibraryImport(Dll, EntryPoint = "FPDF_RenderPageBitmap")]
    internal static partial void RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Dll, EntryPoint = "FPDFText_LoadPage")]
    internal static partial IntPtr TextLoadPage(IntPtr page);

    [LibraryImport(Dll, EntryPoint = "FPDFText_ClosePage")]
    internal static partial void TextClosePage(IntPtr textPage);

    [LibraryImport(Dll, EntryPoint = "FPDFText_CountChars")]
    internal static partial int TextCountChars(IntPtr textPage);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetUnicode")]
    internal static partial uint TextGetUnicode(IntPtr textPage, int index);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetCharBox")]
    internal static partial int TextGetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetText")]
    internal static partial int TextGetText(IntPtr textPage, int startIndex, int count, IntPtr buffer);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetBoundedText")]
    internal static partial int TextGetBoundedText(IntPtr textPage, double left, double top, double right, double bottom, IntPtr buffer, int buflen);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetCharIndexAtPos")]
    internal static partial int TextGetCharIndexAtPos(IntPtr textPage, double x, double y, double xTolerance, double yTolerance);

    [LibraryImport(Dll, EntryPoint = "FPDFText_FindStart")]
    internal static partial IntPtr TextFindStart(IntPtr textPage, IntPtr findWhat, uint flags, int startIndex);

    [LibraryImport(Dll, EntryPoint = "FPDFText_FindNext")]
    internal static partial int TextFindNext(IntPtr handle);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetSchResultIndex")]
    internal static partial int TextGetSchResultIndex(IntPtr handle);

    [LibraryImport(Dll, EntryPoint = "FPDFText_GetSchCount")]
    internal static partial int TextGetSchCount(IntPtr handle);

    [LibraryImport(Dll, EntryPoint = "FPDFText_FindClose")]
    internal static partial void TextFindClose(IntPtr handle);

    [LibraryImport(Dll, EntryPoint = "FPDFBookmark_GetFirstChild")]
    internal static partial IntPtr BookmarkGetFirstChild(IntPtr document, IntPtr bookmark);

    [LibraryImport(Dll, EntryPoint = "FPDFBookmark_GetNextSibling")]
    internal static partial IntPtr BookmarkGetNextSibling(IntPtr document, IntPtr bookmark);

    [LibraryImport(Dll, EntryPoint = "FPDFBookmark_GetTitle")]
    internal static partial uint BookmarkGetTitle(IntPtr bookmark, IntPtr buffer, uint buflen);

    [LibraryImport(Dll, EntryPoint = "FPDFBookmark_GetDest")]
    internal static partial IntPtr BookmarkGetDest(IntPtr document, IntPtr bookmark);

    [LibraryImport(Dll, EntryPoint = "FPDFBookmark_GetAction")]
    internal static partial IntPtr BookmarkGetAction(IntPtr bookmark);

    [LibraryImport(Dll, EntryPoint = "FPDFAction_GetType")]
    internal static partial uint ActionGetType(IntPtr action);

    [LibraryImport(Dll, EntryPoint = "FPDFAction_GetURIPath", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial uint ActionGetUriPath(IntPtr document, IntPtr action, IntPtr buffer, uint buflen);

    [LibraryImport(Dll, EntryPoint = "FPDFDest_GetDestPageIndex")]
    internal static partial int DestGetPageIndex(IntPtr document, IntPtr dest);

    [LibraryImport(Dll, EntryPoint = "FPDFDest_GetLocationInPage")]
    internal static partial int DestGetLocationInPage(
        IntPtr dest,
        out int hasX,
        out int hasY,
        out int hasZoom,
        out float x,
        out float y,
        out float zoom);

    [LibraryImport(Dll, EntryPoint = "FPDFLink_Enumerate")]
    internal static partial int LinkEnumerate(IntPtr page, ref int startPos, out IntPtr linkAnnot);

    [LibraryImport(Dll, EntryPoint = "FPDFLink_GetAnnotRect")]
    internal static partial int LinkGetAnnotRect(IntPtr linkAnnot, out FS_RECTF rect);

    [LibraryImport(Dll, EntryPoint = "FPDFLink_GetDest")]
    internal static partial IntPtr LinkGetDest(IntPtr document, IntPtr link);

    [LibraryImport(Dll, EntryPoint = "FPDFLink_GetAction")]
    internal static partial IntPtr LinkGetAction(IntPtr link);

    [LibraryImport(Dll, EntryPoint = "FPDFAction_GetDest")]
    internal static partial IntPtr ActionGetDest(IntPtr document, IntPtr action);
}
