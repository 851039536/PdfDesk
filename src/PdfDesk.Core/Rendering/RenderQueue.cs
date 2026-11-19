namespace PdfDesk.Rendering;

public sealed class RenderQueue
{
    private readonly object _gate = new();
    private readonly PriorityQueue<TileRequest, (int Priority, long Sequence)> _queue = new();
    private long _sequence;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    public void Enqueue(TileRequest request)
    {
        lock (_gate)
        {
            _queue.Enqueue(request, (request.Priority, _sequence++));
        }
    }

    public bool TryDequeue(out TileRequest request)
    {
        lock (_gate)
        {
            return _queue.TryDequeue(out request, out _);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _queue.Clear();
        }
    }
}
