using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace PdfDesk.Translation;

/// <summary>模型包里的一个文件: 本地相对路径 / 固定 SHA256 / 精确字节数 / 下载源内路径。</summary>
/// <remarks>
/// 为什么连字节数也写死: 校验前先比大小可以跳过明显损坏的文件, 也便于「是否已安装」做零 IO 判断;
/// SHA256 只在首次下载完成时校验一次（每次启动对 345 MB 做哈希会让启动白等两秒）。
///
/// <see cref="RemotePath"/> 与 <see cref="RelativePath"/> 分开的原因:
/// 上游 ModelScope 仓库把三个 ONNX 权重放在 <c>onnx/</c> 子目录下, 而本地安装布局必须保持扁平 ——
/// MarianTranslator 是按「目录 + 文件名」直接加载的。
/// </remarks>
public sealed record OfflinePackFile(
    string RelativePath, string Sha256, long Size, string? RemotePath = null)
{
    /// <summary>下载源里的文件路径; 未单独指定时与本地相对路径相同</summary>
    public string DownloadPath => RemotePath ?? RelativePath;
}

/// <summary>
/// 离线翻译包 (OPUS-MT 中↔英 int8) 的清单、下载与安装状态。
///
/// 关键取舍:
/// - **模型不进 exe**: 两个方向合计约 345 MB; 首次使用时从 ModelScope 下载到本地, 不用则完全不占空间。
/// - **只有 ModelScope 一个来源**: huggingface.co 在部分网络下不可达; 文件与哈希全部写死,
///   上游改动会显式报「校验失败」而不是让模型悄悄变样。
/// - 下载先写 <c>.part</c> 再原子改名, 中途断网/关窗不会留下半个 onnx 让推理崩在奇怪的地方。
/// </summary>
public static class OfflineTranslationManifest
{
    /// <summary>下载来源 (界面提示与知情同意文案共用)</summary>
    public const string Host = "www.modelscope.cn";

    private const string ModelsRoot = "https://www.modelscope.cn/api/v1/models";

    // 两个方向各自 7 个文件。哈希与大小来自 SnipasteOCR 2026-12 实测下载 (int8 量化版)。
    // 三个 ONNX 权重在模型仓库的 onnx/ 子目录下; 本地仍按扁平文件名存放。
    private static readonly OfflinePackFile[] EnZhFiles =
    [
        new("encoder_model_quantized.onnx",
            "d3b7912bf6a9bd27e4c074c2df91d4ff3d5b4bc5f7f6c8d7cc9c805c98fbafee", 52_899_742,
            "onnx/encoder_model_quantized.onnx"),
        new("decoder_model_quantized.onnx",
            "2c66a3981099b40edbb3a0d65e015d05964d42fecb9780f8422776eff5939112", 59_842_102,
            "onnx/decoder_model_quantized.onnx"),
        new("decoder_with_past_model_quantized.onnx",
            "ae0e8420f002b7202ab1d5e1fc4f8843ba65bb99362520527089171f2b3351b5", 56_570_638,
            "onnx/decoder_with_past_model_quantized.onnx"),
        new("vocab.json",
            "22c957348eed495ee925afc40a36da3e387c8a34a734c8486967c2dca271613e", 1_747_795),
        new("source.spm",
            "5775ddc9e3ff2fae91554da56468ad35ff56edaba870fea74447bc7234bfdaa8", 806_435),
        new("target.spm",
            "81dc94efa84e4025ef38d25d5d07429fe41e3eb29d44003f1db6fe98487b0052", 804_600),
        new("config.json",
            "4727d1229a04f95bf6f39abf949d8080615433d99d6ebd85f81c09edd247d5fa", 1_503),
    ];

    private static readonly OfflinePackFile[] ZhEnFiles =
    [
        new("encoder_model_quantized.onnx",
            "84d5e171b626bc8b6b220d022ac58696e9528c25deeacca62b5cbf4364547a99", 52_899_742,
            "onnx/encoder_model_quantized.onnx"),
        new("decoder_model_quantized.onnx",
            "debcc3054b9ff9aaed972bd6e251a459abe1e2f1402da1efa63163dc2f46ef73", 59_842_102,
            "onnx/decoder_model_quantized.onnx"),
        new("decoder_with_past_model_quantized.onnx",
            "fbc484152fad41788c729d184058261b2a55d84eed270efa59f0ece477494e00", 56_570_638,
            "onnx/decoder_with_past_model_quantized.onnx"),
        new("vocab.json",
            "08a119a1defd522fa047cb5e3bfe3e89633e96caa38ced0dc9cee7ef1021a011", 1_747_906),
        new("source.spm",
            "e27a3a1b539f4959ec72ea60e453f49156289f95d4e6000b29332efc45616203", 804_677),
        new("target.spm",
            "6a881f4717cd7265f53fea54fd3dc689c767c05338fac7a4590f3088cb2d7855", 806_530),
        new("config.json",
            "293d318fce41dbf04114eac45037bb88a32d7c4ee21011a75e24a8b98ca45ad1", 1_389),
    ];

    private static readonly HttpClient Http = CreateHttpClient();

    private static string RepoOf(OfflineDirection direction)
        => direction == OfflineDirection.EnZh ? "Xenova/opus-mt-en-zh" : "Xenova/opus-mt-zh-en";

    /// <summary>该方向的模型文件清单</summary>
    public static IReadOnlyList<OfflinePackFile> Files(OfflineDirection direction)
        => direction == OfflineDirection.EnZh ? EnZhFiles : ZhEnFiles;

    /// <summary>每个方向的安装目录名</summary>
    public static string NameOf(OfflineDirection direction)
        => direction == OfflineDirection.EnZh ? "en-zh" : "zh-en";

    /// <summary>该方向的安装目录（root = %LOCALAPPDATA%\PdfDesk\models\translate）</summary>
    public static string DirectoryOf(string root, OfflineDirection direction)
        => Path.Combine(root, NameOf(direction));

    /// <summary>两个方向合计的下载体积 (界面文案用)</summary>
    public static long TotalDownloadBytes => EnZhFiles.Sum(f => f.Size) + ZhEnFiles.Sum(f => f.Size);

    /// <summary>是否已安装: 只比对文件是否存在与字节数（启动路径上不做 345 MB 哈希）</summary>
    public static bool IsInstalled(string root, OfflineDirection direction)
        => IsInstalledIn(DirectoryOf(root, direction), direction);

    /// <summary>两个方向是否都已安装 (设置界面与「包已就绪」的唯一判据)</summary>
    public static bool IsFullyInstalled(string root)
        => IsInstalled(root, OfflineDirection.EnZh) && IsInstalled(root, OfflineDirection.ZhEn);

    private static bool IsInstalledIn(string directory, OfflineDirection direction)
    {
        try
        {
            foreach (var file in Files(direction))
            {
                var path = Path.Combine(directory, file.RelativePath);
                if (!File.Exists(path) || new FileInfo(path).Length != file.Size)
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            // 无权限/路径异常一律按「未安装」处理, 让界面提示重新下载而不是崩溃
            return false;
        }
    }

    /// <summary>删除已下载的模型 (忽略失败; 调用方应先释放引擎)</summary>
    public static void Delete(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch
        {
            // 文件被占用 (正在翻译) 时删不掉, 不影响本次运行
        }
    }

    /// <summary>
    /// 下载 URL: ModelScope 的 openapi 文件接口, 已验证可直接 GET 二进制。
    /// <paramref name="relativePath"/> 是本地文件名; 真正的下载路径由清单里的
    /// <see cref="OfflinePackFile.DownloadPath"/> 决定 (ONNX 权重在 onnx/ 子目录)。
    /// </summary>
    public static string FileUrl(OfflineDirection direction, string relativePath)
    {
        var file = Files(direction).FirstOrDefault(
            f => string.Equals(f.RelativePath, relativePath, StringComparison.Ordinal));
        string remote = file?.DownloadPath ?? relativePath;
        return $"{ModelsRoot}/{RepoOf(direction)}/repo?Revision=master&FilePath={remote}";
    }

    /// <summary>
    /// 下载用的 HttpClient。
    ///
    /// **必须显式带 User-Agent**: ModelScope 的文件接口会 302 到 CDN, 而 CDN 对空 UA 直接返回
    /// 403 (实测: curl -A "" → 403; 任意 UA → 200/206)。HttpClient 默认不发 UA。
    /// </summary>
    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PdfDesk/1.2");
        return client;
    }

    // 下载串行化: 设置窗口连点「下载」不应该并发写同一批 .part 文件
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    /// <summary>
    /// 下载并安装两个方向的模型。
    /// <paramref name="progress"/> 报告 0..1 的总体进度; 单文件失败会删除它的 .part 并抛异常,
    /// 已完成的文件保留 (重试时跳过), 因此重试是增量而不是从头再来。
    /// </summary>
    public static async Task DownloadAsync(
        string root, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long total = TotalDownloadBytes;
            long done = 0;

            foreach (var direction in (OfflineDirection[])[OfflineDirection.EnZh, OfflineDirection.ZhEn])
            {
                string dir = DirectoryOf(root, direction);
                Directory.CreateDirectory(dir);

                foreach (var file in Files(direction))
                {
                    string target = Path.Combine(dir, file.RelativePath);
                    if (File.Exists(target) && new FileInfo(target).Length == file.Size)
                    {
                        done += file.Size;
                        progress?.Report((double)done / total);
                        continue;
                    }

                    await DownloadFileAsync(direction, file, target, done,
                        bytes => progress?.Report((double)(done + bytes) / total),
                        cancellationToken).ConfigureAwait(false);

                    done += file.Size;
                    progress?.Report((double)done / total);
                }
            }
        }
        finally
        {
            DownloadGate.Release();
        }
    }

    private static async Task DownloadFileAsync(
        OfflineDirection direction, OfflinePackFile file, string target, long done,
        Action<long> report, CancellationToken cancellationToken)
    {
        string part = target + ".part";
        DeleteFileQuiet(part);

        using (var response = await Http.GetAsync(
                   FileUrl(direction, file.RelativePath), HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken).ConfigureAwait(false))
        {
            // 不用 EnsureSuccessStatusCode: 它的英文异常会原样弹给用户 (只有 "404 (Not Found)"),
            // 既不说哪个文件, 也不说该做什么。
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                DeleteFileQuiet(part);
                throw new InvalidDataException(
                    $"下载源上找不到离线翻译模型文件（HTTP 404：{file.DownloadPath}）。" +
                    "上游仓库可能调整了目录结构，请更新程序后重试。");
            }

            if (!response.IsSuccessStatusCode)
            {
                DeleteFileQuiet(part);
                throw new InvalidDataException(
                    $"下载离线翻译模型失败（HTTP {(int)response.StatusCode}：{file.DownloadPath}），" +
                    "请稍后重试或检查网络代理。");
            }

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var sink = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 1 << 16, useAsync: true);

            var buffer = new byte[1 << 16];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await sink.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                report(received);
            }
        }

        // 大小与哈希都对不上时不覆盖原文件: 宁可让「未安装」继续显示, 也不让坏模型进推理
        var info = new FileInfo(part);
        if (info.Length != file.Size || !string.Equals(ComputeSha256(part), file.Sha256, StringComparison.Ordinal))
        {
            DeleteFileQuiet(part);
            throw new InvalidDataException(
                $"离线翻译模型校验失败（{file.RelativePath}），请重试或检查网络代理。");
        }

        File.Move(part, target, overwrite: true);
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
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
            // 删不掉就留着, 下次还会覆盖写
        }
    }
}
