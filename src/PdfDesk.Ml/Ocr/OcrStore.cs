using System.Text.Json;
using System.Text.Json.Serialization;
using PdfDesk.Ocr;

namespace PdfDesk.Ml.Ocr;

/// <summary>
/// 每文档一份的 OCR 结果缓存（内存 + JSON 落盘）。
///
/// 为什么落盘：扫描件识别很贵（每页数百毫秒），重启后还要能搜索；
/// 为什么按文件 (length, mtime) 做键：内容哈希对 300 MB 扫描件太慢。
/// 目录上限与 LRU 清理保证不会无限增长。
/// </summary>
public sealed class OcrStore
{
    private const long MaxDirectoryBytes = 64L * 1024 * 1024;
    private const int MaxDocuments = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _gate = new();
    private readonly Dictionary<int, OcrPageText> _pages = new();
    private readonly string _path;
    private bool _loaded;

    public OcrStore(
        string rootDirectory, string documentPath, long length, DateTime lastWriteUtc,
        int pageCount, string engineId, int dpi)
    {
        Directory = Path.Combine(rootDirectory, "ocr");
        Key = OcrCacheKey.Compute(documentPath, length, lastWriteUtc, pageCount, engineId, dpi);
        _path = Path.Combine(Directory, Key + ".json");
    }

    public string Directory { get; }

    public string Key { get; }

    /// <summary>已经缓存的页数</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _pages.Count;
            }
        }
    }

    public bool TryGet(int pageIndex, out OcrPageText? page)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _pages.TryGetValue(pageIndex, out page);
        }
    }

    /// <summary>写入内存缓存；落盘由 <see cref="Flush"/> 控制（整篇识别时每 10 页写一次）。</summary>
    public void Put(OcrPageText page)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            _pages[page.PageIndex] = page;
        }
    }

    /// <summary>把全部已识别页写回磁盘（原子写）；没有内容时删除旧文件。</summary>
    public void Flush()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            if (_pages.Count == 0)
            {
                DeleteFileQuiet(_path);
                return;
            }

            var document = new StoredDocument
            {
                Schema = OcrCacheKey.SchemaVersion,
                PageCount = _pages.Keys.DefaultIfEmpty(0).Max() + 1,
                Pages = _pages.Values
                    .OrderBy(p => p.PageIndex)
                    .Select(p => new StoredPage
                    {
                        Page = p.PageIndex,
                        Lines = [.. p.Lines.Select(l => new StoredLine
                        {
                            Text = l.Text,
                            Confidence = l.Confidence,
                            L = l.Left,
                            B = l.Bottom,
                            R = l.Right,
                            T = l.Top,
                        })],
                    })
                    .ToList(),
            };

            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                string temporary = _path + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
                File.Move(temporary, _path, overwrite: true);
                Prune();
            }
            catch
            {
                // 落盘失败不影响本次阅读；下次识别会重新写
            }
        }
    }

    /// <summary>清空该文档的缓存（删除文件 + 内存）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _pages.Clear();
            _loaded = true;
            DeleteFileQuiet(_path);
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            StoredDocument? document = JsonSerializer.Deserialize<StoredDocument>(File.ReadAllText(_path), JsonOptions);
            if (document is null || document.Schema != OcrCacheKey.SchemaVersion)
            {
                return;
            }

            foreach (StoredPage page in document.Pages)
            {
                var lines = page.Lines
                    .Where(l => !string.IsNullOrWhiteSpace(l.Text))
                    .Select(l => new OcrLine(l.Text, l.Confidence, l.L, l.B, l.R, l.T))
                    .ToArray();
                _pages[page.Page] = new OcrPageText(page.Page, OcrReadingOrder.Sort(lines));
            }
        }
        catch
        {
            // 缓存损坏/无权限：按空缓存处理，重新识别即可
            _pages.Clear();
        }
    }

    /// <summary>目录超过 64 MB 或 50 个文档时，按最后写入时间删除最旧的。</summary>
    private void Prune()
    {
        try
        {
            var files = new DirectoryInfo(Directory)
                .GetFiles("*.json")
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();
            long total = files.Sum(f => f.Length);
            int count = files.Count;

            foreach (var file in files)
            {
                if (count <= MaxDocuments && total <= MaxDirectoryBytes)
                {
                    break;
                }

                if (string.Equals(file.FullName, _path, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    long length = file.Length;
                    file.Delete();
                    total -= length;
                    count--;
                }
                catch
                {
                    // 单个文件删不掉就跳过，下一次再清
                }
            }
        }
        catch
        {
            // 清理失败不影响功能
        }
    }

    private static void DeleteFileQuiet(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 被占用/只读：忽略
        }
    }

    // ===== JSON 模型（字段短，扫描件行数多时体积更小） =====

    private sealed class StoredDocument
    {
        public int Schema { get; set; }

        public int PageCount { get; set; }

        public List<StoredPage> Pages { get; set; } = [];
    }

    private sealed class StoredPage
    {
        public int Page { get; set; }

        public List<StoredLine> Lines { get; set; } = [];
    }

    private sealed class StoredLine
    {
        public string Text { get; set; } = "";

        public float Confidence { get; set; }

        public double L { get; set; }

        public double B { get; set; }

        public double R { get; set; }

        public double T { get; set; }
    }
}
