namespace PdfDesk.Rendering;

/// <summary>Byte-accounted LRU cache for rendered tiles.</summary>
public sealed class TileCache
{
    private readonly object _gate = new();
    private readonly Dictionary<TileKey, LinkedListNode<Entry>> _map = new();
    private readonly LinkedList<Entry> _lru = new();
    private long _bytes;

    public TileCache(long budgetBytes = 256L * 1024 * 1024)
    {
        BudgetBytes = budgetBytes;
    }

    public long BudgetBytes { get; set; }

    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _map.Count;
            }
        }
    }

    public long Hits { get; private set; }

    public long Misses { get; private set; }

    public bool TryGet(TileKey key, out TilePixels pixels)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                Hits++;
                pixels = node.Value.Pixels;
                return true;
            }

            Misses++;
            pixels = null!;
            return false;
        }
    }

    public bool Contains(TileKey key)
    {
        lock (_gate)
        {
            return _map.ContainsKey(key);
        }
    }

    public void Add(TileKey key, TilePixels pixels)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _bytes -= existing.Value.Pixels.ByteCount;
                _map.Remove(key);
            }

            var node = new LinkedListNode<Entry>(new Entry(key, pixels));
            _lru.AddFirst(node);
            _map[key] = node;
            _bytes += pixels.ByteCount;

            TrimLocked(keepKey: key);
        }
    }

    public bool Remove(TileKey key)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var node))
            {
                return false;
            }

            _map.Remove(key);
            _lru.Remove(node);
            _bytes -= node.Value.Pixels.ByteCount;
            return true;
        }
    }

    /// <summary>Drops cached tiles that were produced for other scales/rotations first.</summary>
    public void TrimExcept(int pageIndex, int scaleBucket, int rotationQuarter)
    {
        lock (_gate)
        {
            var node = _lru.Last;
            while (node is not null)
            {
                var previous = node.Previous;
                if (node.Value.Key.PageIndex != pageIndex ||
                    node.Value.Key.ScaleBucket != scaleBucket ||
                    node.Value.Key.RotationQuarter != rotationQuarter)
                {
                    if (_bytes > BudgetBytes)
                    {
                        RemoveNodeLocked(node);
                    }
                }

                node = previous;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _lru.Clear();
            _bytes = 0;
        }
    }

    private void TrimLocked(TileKey keepKey)
    {
        var node = _lru.Last;
        while (_bytes > BudgetBytes && node is not null)
        {
            var previous = node.Previous;
            if (!node.Value.Key.Equals(keepKey))
            {
                RemoveNodeLocked(node);
            }

            node = previous;
        }
    }

    private void RemoveNodeLocked(LinkedListNode<Entry> node)
    {
        _map.Remove(node.Value.Key);
        _lru.Remove(node);
        _bytes -= node.Value.Pixels.ByteCount;
    }

    private readonly record struct Entry(TileKey Key, TilePixels Pixels);
}
