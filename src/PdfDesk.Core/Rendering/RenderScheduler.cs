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
    private bool _disposed;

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
            while (!_cts.IsCancellationRequested)
            {
                if (!_queue.TryDequeue(out TileRequest request))
                {
                    _signal.Wait(50);
                    _signal.Reset();
                    continue;
                }

                if (request.Generation != Generation)
                {
                    continue;
                }

                try
                {
                    TilePixels? pixels = renderer.Render(document, request);
                    if (pixels is null)
                    {
                        continue;
                    }

                    _cache.Add(request.Key, pixels);
                    TileReady?.Invoke(request.Key);
                }
                catch (Exception ex)
                {
                    TileFailed?.Invoke(request.Key, ex);
                }
            }
        }
        finally
        {
            document.Dispose();
        }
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

        foreach (Thread thread in _threads)
        {
            thread.Join(1500);
        }

        _cts.Dispose();
        _signal.Dispose();
    }
}
