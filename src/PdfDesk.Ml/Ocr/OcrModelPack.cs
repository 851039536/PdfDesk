using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace PdfDesk.Ml.Ocr;

/// <summary>
/// Medium 识别模型包（约 96 MB zip / 139 MB 解压）的安装、下载与删除。
///
/// 模型不进安装包：Tiny 内嵌在程序集里，Medium 由用户按需下载到
/// %LOCALAPPDATA%\PdfDesk\models\ocr\medium（或从本地 zip 导入）。
/// 每个文件的大小与 SHA256 由 tools/PdfDesk.MlExport 生成，安装时校验；
/// 校验失败不会覆盖现有模型，避免「看起来装好了、识别却崩」。
/// </summary>
public static class OcrModelPack
{
    /// <summary>默认下载地址（发布资产）；私有仓库不可匿名下载时，设置里可改或本地导入。</summary>
    public const string DefaultUrl =
        "https://github.com/851039536/PdfDesk/releases/download/ocr-medium-v1/PdfDesk-ocr-medium-v1.zip";

    private static readonly HttpClient Http = CreateHttpClient();

    public static string Directory => OcrMediaPaths.MediumModelDirectory;

    /// <summary>是否四个文件都存在且大小一致（启动路径上不做哈希）</summary>
    public static bool IsInstalled
    {
        get
        {
            try
            {
                return MediumPackManifest.Files.All(file =>
                {
                    string path = Path.Combine(Directory, file.Name);
                    return File.Exists(path) && new FileInfo(path).Length == file.Size;
                });
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>删除已安装模型（调用方应先释放识别引擎，否则文件可能被占用）</summary>
    public static void Delete()
    {
        try
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
        catch
        {
            // 被占用时删不掉；下次识别会继续用旧模型
        }
    }

    /// <summary>
    /// 从 zip 安装：逐文件校验大小与 SHA256，全部通过后才替换正式目录。
    /// 只接受清单里的文件名，天然挡住 zip-slip。
    /// </summary>
    public static void InstallFromZip(string zipPath)
    {
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("找不到模型包：" + zipPath, zipPath);
        }

        string staging = Directory + ".installing";
        if (System.IO.Directory.Exists(staging))
        {
            System.IO.Directory.Delete(staging, recursive: true);
        }

        System.IO.Directory.CreateDirectory(staging);

        try
        {
            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                foreach (MediumPackFile file in MediumPackManifest.Files)
                {
                    ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(
                        e => string.Equals(Path.GetFileName(e.FullName), file.Name, StringComparison.OrdinalIgnoreCase));
                    if (entry is null)
                    {
                        throw new InvalidDataException($"模型包里缺少 {file.Name}（可能不是 PdfDesk 的 OCR 模型包）。");
                    }

                    string target = Path.Combine(staging, file.Name);
                    entry.ExtractToFile(target, overwrite: true);

                    var info = new FileInfo(target);
                    if (info.Length != file.Size || !string.Equals(Hash(target), file.Sha256, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"模型文件校验失败：{file.Name}。请重新下载。");
                    }
                }
            }

            Delete();
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(Directory)!);
            System.IO.Directory.Move(staging, Directory);
        }
        finally
        {
            try
            {
                if (System.IO.Directory.Exists(staging))
                {
                    System.IO.Directory.Delete(staging, recursive: true);
                }
            }
            catch
            {
                // 清理失败不影响安装结果
            }
        }
    }

    /// <summary>
    /// 下载 zip 并安装；<paramref name="progress"/> 报告 0..1。
    /// 失败保留已下载的 .part 之外不留半成品目录。
    /// </summary>
    public static async Task DownloadAsync(
        string? url, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        string effective = string.IsNullOrWhiteSpace(url) ? DefaultUrl : url.Trim();
        if (!Uri.TryCreate(effective, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidDataException("下载地址无效：请填写 http(s) 开头的 zip 地址，或改用本地导入。");
        }

        string part = Path.Combine(Path.GetTempPath(), "pdfdesk-ocr-medium-" + Guid.NewGuid().ToString("N") + ".zip.part");
        try
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            using (var response = await Http.SendAsync(
                       request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new InvalidDataException(
                        "下载源上找不到 Medium 模型包（HTTP 404）。请在设置里换一个下载地址，或从本地 zip 导入。");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidDataException(
                        $"下载 Medium 模型包失败（HTTP {(int)response.StatusCode}），请稍后重试或检查网络代理。");
                }

                long? total = response.Content.Headers.ContentLength;
                await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var sink = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None,
                    bufferSize: 1 << 16, useAsync: true);

                var buffer = new byte[1 << 16];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await sink.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (total is > 0)
                    {
                        progress?.Report((double)received / total.Value);
                    }
                }
            }

            progress?.Report(1.0);
            InstallFromZip(part);
        }
        finally
        {
            try
            {
                if (File.Exists(part))
                {
                    File.Delete(part);
                }
            }
            catch
            {
                // 临时文件删不掉无妨
            }
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PdfDesk/1.2");
        return client;
    }

    private static string Hash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
