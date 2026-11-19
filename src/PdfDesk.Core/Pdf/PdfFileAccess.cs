using System.Runtime.InteropServices;
using PdfDesk.Interop;

namespace PdfDesk.Pdf;

/// <summary>Streams a file into PDFium without copying the whole document into memory.</summary>
internal sealed unsafe class PdfFileAccess : IDisposable
{
    private readonly FileStream _stream;
    // The delegate must stay rooted for as long as PDFium calls into it.
    private readonly FPDF_GetBlockDelegate _getBlock;
    private readonly GCHandle _self;
    private FPDF_FILEACCESS _access;
    private bool _disposed;

    public PdfFileAccess(string path)
    {
        _stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.RandomAccess);

        long length = _stream.Length;
        if (length > uint.MaxValue)
        {
            _stream.Dispose();
            throw new PdfiumException(PdfError.File, path);
        }

        _getBlock = GetBlock;
        _self = GCHandle.Alloc(this);
        _access = new FPDF_FILEACCESS
        {
            m_FileLen = (uint)length,
            m_GetBlock = Marshal.GetFunctionPointerForDelegate(_getBlock),
            m_Param = GCHandle.ToIntPtr(_self),
        };
    }

    public ref FPDF_FILEACCESS Access => ref _access;

    private int GetBlock(IntPtr param, uint position, IntPtr buffer, uint size)
    {
        try
        {
            if (_disposed || buffer == IntPtr.Zero || size == 0)
            {
                return 0;
            }

            var destination = new Span<byte>((void*)buffer, (int)size);
            int total = 0;
            while (total < destination.Length)
            {
                int read = RandomAccess.Read(
                    _stream.SafeFileHandle,
                    destination[total..],
                    position + total);
                if (read <= 0)
                {
                    return 0;
                }

                total += read;
            }

            return 1;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }
}
