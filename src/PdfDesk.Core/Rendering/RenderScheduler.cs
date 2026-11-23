using System.Runtime.InteropServices;
using PdfDesk.Pdf;

namespace PdfDesk.Rendering;

/// <summary>
/// Owns a small pool of render threads. Each worker opens its own PDFium
/// document because PDFium documents are not safe to share across threads.
/// </summary>
public sealed class RenderScheduler : IDisposable
{
    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    private readonly string _path;
    private readonly string? _password;
    private readonly TileCache _cache;
    private readonly RenderQueue _queue = new();
    private readonly ManualResetEventSlim _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Thread> _threads = new();
    private int _generation;
    private volatile bool _disposed;

    public RenderScheduler(string path, TileCache cache, int workerCount = 2, string? password = null)
    {
        _path = path;
        _password = password;
        _cache = cache;
        workerCount = Math.Clamp(workerCount, 1, 4);

        for (int i = 0; i < workerCount; i++)
        {
            var thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = $"PdfDesk.Render{i}",
            };
            _threads.Add(thread);
            thread.Start();
        }
    }

    public event Action<TileKey>? TileReady;

    public event Action<TileKey, Exception>? TileFailed;

    /// <summary>
    /// Raised when a queued request is discarded because a newer generation
    /// superseded it. The key must not be treated as unrenderable: the owner
    /// only needs to release its pending marker.
    /// </summary>
    public event Action<TileKey>? TileDropped;

    public event Action<Exception>? WorkerFailed;


    public int Generation => Volatile.Read(ref _generation);

    public int SetGeneration() => Interlocked.Increment(ref _generation);

    public void Enqueue(TileRequest request)
    {
        if (_disposed)
        {
            return;
        }

        _queue.Enqueue(request);
        _signal.Set();
    }

    private void WorkerLoop()
    {
        // PDFium's Windows font fallback touches system font APIs; initialize COM
        // on the raw thread so non-embedded fonts still resolve.
        _ = CoInitializeEx(IntPtr.Zero, 0);
        try
        {
            RunWorker();
        }
        finally
        {
            CoUninitialize();
        }
    }

    private void RunWorker()
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(_path, _password);
        }
        catch (Exception ex)
        {
            WorkerFailed?.Invoke(ex);
            return;
        }

        try
        {
            using var renderer = new TileRenderer();
            while (!_disposed && !_cts.IsCancellationRequested)
            {
                if (!_queue.TryDequeue(out TileRequest request))
                {
                    _signal.Wait(50);
                    _signal.Reset();
                    continue;
                }

                // Superseded request: the owner must still hear about it, otherwise
                // its pending marker keeps the key from ever being requested again.
                if (request.Generation != Generation)
                {
                    TileDropped?.Invoke(request.Key);
                    continue;
                }

                TilePixels? pixels;
                try
                {
                    pixels = renderer.Render(document, request);
                }
                catch (Exception ex)
                {
                    ReportFailure(request, ex);
                    continue;
                }

                if (pixels is null)
                {
                    // Unreadable page or a tile beyond the size limit. Retrying gives
                    // the same result, so report a failure instead of silently
                    // dropping the request (a silent drop leaves the area blank).
                    ReportFailure(request, new InvalidOperationException("tile could not be rendered"));
                    continue;
                }

                if (_disposed)
                {
                    break;
                }

                _cache.Add(request.Key, pixels);
                TileReady?.Invoke(request.Key);
            }
        }
        finally
        {
            document.Dispose();
        }
    }

    private void ReportFailure(TileRequest request, Exception exception)
    {
        if (_disposed)
        {
            return;
        }

        if (request.Generation != Generation)
        {
            TileDropped?.Invoke(request.Key);
            return;
        }

        TileFailed?.Invoke(request.Key, exception);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _signal.Set();

        // One shared deadline: closing a tab must not block the UI thread per worker.
        long deadline = Environment.TickCount64 + 3000;
        bool allExited = true;
        foreach (Thread thread in _threads)
        {
            int remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0 || !thread.Join(remaining))
            {
                allExited = false;
            }
        }

        // Disposing the wait handle / token source while a worker is still parked
        // in Wait() throws ObjectDisposedException on a background thread, which
        // takes the whole process down. A late worker only reads IsCancellationRequested
        // (safe after disposal), so leaving these alive is the lesser evil.
        if (allExited)
        {
            _cts.Dispose();
            _signal.Dispose();
        }
    }
}
