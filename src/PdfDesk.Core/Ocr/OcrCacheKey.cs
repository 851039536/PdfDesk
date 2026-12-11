using System.Security.Cryptography;
using System.Text;

namespace PdfDesk.Ocr;

/// <summary>
/// OCR 结果缓存的稳定键：文件身份 + 引擎/档位 + DPI + schema 版本。
///
/// 文件被替换、升级识别模型或改清晰度后键都会变，旧缓存自然失效；
/// 不用内容哈希（对 300 MB 的扫描件算哈希会让打开变慢），沿用文件变更检测的
/// <c>(length, mtime)</c> 快照即可。
/// </summary>
public static class OcrCacheKey
{
    public const int SchemaVersion = 1;

    public static string Compute(
        string path, long length, DateTime lastWriteUtc, int pageCount,
        string engineId, int dpi, int schema = SchemaVersion)
    {
        string identity = $"{Path.GetFullPath(path)}|{length}|{lastWriteUtc.Ticks}|{pageCount}|{engineId}|{dpi}|{schema}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }
}
