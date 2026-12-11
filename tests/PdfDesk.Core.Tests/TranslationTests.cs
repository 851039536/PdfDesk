using System.Net;
using System.Text.Json;
using PdfDesk.Storage;
using PdfDesk.Translation;
using Xunit;

namespace PdfDesk.Core.Tests;

public class TranslateClientTests
{
    [Fact]
    public void RequestBodyDisablesThinkingOnlyForOfficialEndpoint()
    {
        string official = TranslateClient.BuildRequestBody("deepseek-flash", "简体中文", "hello", disableThinking: true);
        string custom = TranslateClient.BuildRequestBody("qwen", "简体中文", "hello", disableThinking: false);

        Assert.Contains("\"thinking\"", official);
        Assert.Contains("\"disabled\"", official);
        Assert.DoesNotContain("\"thinking\"", custom);
    }

    [Fact]
    public void RequestBodyUsesImperativePromptAndDelimiters()
    {
        string json = TranslateClient.BuildRequestBody("deepseek-flash", "简体中文", "The quick brown fox");
        using var doc = JsonDocument.Parse(json);
        JsonElement messages = doc.RootElement.GetProperty("messages");

        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("只输出目标语言的译文", messages[0].GetProperty("content").GetString());

        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        string user = messages[1].GetProperty("content").GetString()!;
        Assert.StartsWith("把 <原文> 之间的内容翻译成简体中文", user);
        Assert.Contains("<原文>\nThe quick brown fox\n</原文>", user);

        Assert.Equal(0.2, doc.RootElement.GetProperty("temperature").GetDouble());
        Assert.True(doc.RootElement.TryGetProperty("max_tokens", out _));
    }

    [Fact]
    public void LimitInputNeverSplitsSurrogatePair()
    {
        string text = new string('a', TranslateClient.MaxInputChars - 1) + "😀tail";
        string limited = TranslateClient.LimitInput(text, out bool truncated);

        Assert.True(truncated);
        Assert.Equal(TranslateClient.MaxInputChars - 1, limited.Length);
        Assert.DoesNotContain('\uFFFD', limited);
    }

    [Fact]
    public void EndpointResolutionHandlesEmptyFullAndInvalidValues()
    {
        Assert.True(TranslateClient.TryResolveEndpoint("", out string official));
        Assert.Equal(TranslateClient.OfficialEndpoint, official);

        Assert.True(TranslateClient.TryResolveEndpoint("http://127.0.0.1:11434/v1/", out string local));
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", local);

        Assert.True(TranslateClient.TryResolveEndpoint("https://example.com/chat/completions", out string full));
        Assert.Equal("https://example.com/chat/completions", full);

        Assert.False(TranslateClient.TryResolveEndpoint("not a url", out _));
        Assert.False(TranslateClient.TryResolveEndpoint("ftp://example.com", out _));
    }

    [Fact]
    public void ParseResponseReadsContentUsageAndTruncation()
    {
        const string json = """
            {"choices":[{"message":{"role":"assistant","content":" 译文 "},"finish_reason":"length"}],
             "usage":{"prompt_tokens":12,"completion_tokens":7,"total_tokens":19}}
            """;

        TranslateResult result = TranslateClient.ParseResponse(json, HttpStatusCode.OK);

        Assert.True(result.Ok);
        Assert.Equal("译文", result.Text);
        Assert.True(result.Truncated);
        Assert.Equal(12, result.PromptTokens);
        Assert.Equal(7, result.CompletionTokens);
    }

    [Fact]
    public void ParseResponseMapsApiErrorsAndHttpFailures()
    {
        TranslateResult auth = TranslateClient.ParseResponse(
            """{"error":{"message":"invalid key"}}""", HttpStatusCode.Unauthorized);
        Assert.False(auth.Ok);
        Assert.Contains("鉴权失败", auth.Error);

        TranslateResult busy = TranslateClient.ParseResponse("{}", HttpStatusCode.TooManyRequests);
        Assert.Contains("稍后重试", busy.Error);

        TranslateResult garbage = TranslateClient.ParseResponse("not json", HttpStatusCode.OK);
        Assert.False(garbage.Ok);
        Assert.Contains("无法解析", garbage.Error);
    }

    [Fact]
    public void RetryPolicyOnlyCoversRateLimitAndUnavailable()
    {
        Assert.True(TranslateClient.ShouldRetry(HttpStatusCode.TooManyRequests));
        Assert.True(TranslateClient.ShouldRetry(HttpStatusCode.ServiceUnavailable));
        Assert.False(TranslateClient.ShouldRetry(HttpStatusCode.Unauthorized));
        Assert.False(TranslateClient.ShouldRetry(HttpStatusCode.BadRequest));
    }
}

public class TranslationDirectionTests
{
    [Theory]
    [InlineData("这是一段中文文本", "English")]
    [InlineData("This is an English sentence", "简体中文")]
    [InlineData("12345", "简体中文")]
    public void AutoDirectionPicksOppositeLanguage(string text, string expected)
    {
        TranslationDirection direction = TranslationDirectionResolver.ResolveDirection(
            text, TranslationSettings.AutoTarget);

        Assert.True(direction.Auto);
        Assert.Equal(expected, direction.Target);
    }

    [Fact]
    public void ExplicitTargetIsKeptVerbatim()
    {
        TranslationDirection direction = TranslationDirectionResolver.ResolveDirection("中文", "日本語");

        Assert.False(direction.Auto);
        Assert.Equal("日本語", direction.Target);
        Assert.Equal("日本語", direction.Label);
    }

    [Fact]
    public void EchoDetectionOnlyFiresForWrongLanguageOutput()
    {
        Assert.True(TranslationDirectionResolver.LooksLikeEcho(
            "This is a long english sentence", "This is a long english sentence", "简体中文"));

        Assert.False(TranslationDirectionResolver.LooksLikeEcho(
            "This is a long english sentence", "这是一段很长的英文句子", "简体中文"));

        // 纯代码/型号名不该硬判失败
        Assert.False(TranslationDirectionResolver.LooksLikeEcho("ABC-123", "ABC-123", "简体中文"));
    }
}

public class TranslationRouterTests
{
    private sealed class FakeOffline(bool installed) : IOfflineTranslation
    {
        public int Calls { get; private set; }

        public bool IsInstalled(OfflineDirection direction) => installed;

        public Task<TranslateResult> TranslateAsync(OfflinePlan plan, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new TranslateResult(true, "offline", null, 0, 0, EngineName: "offline-opus-mt"));
        }

        public void Release()
        {
        }
    }

    private static TranslationSettings Settings(
        bool offline = false, string baseUrl = "", string apiKey = "", bool consent = false, string target = "")
        => new(offline, target, baseUrl, "deepseek-flash", apiKey, consent);

    [Fact]
    public void CloudRequiresConsentThenKeyAndNeverFallsBackOnInvalidEndpoint()
    {
        Assert.False(TranslationRouter.TryPrepare(
            "hello", "", Settings(), null, out _, out TranslationRouteError consentError));
        Assert.Equal(TranslationRouteError.CloudConsentMissing, consentError.Code);

        Assert.False(TranslationRouter.TryPrepare(
            "hello", "", Settings(consent: true), null, out _, out TranslationRouteError keyError));
        Assert.Equal(TranslationRouteError.CloudNotConfigured, keyError.Code);

        Assert.False(TranslationRouter.TryPrepare(
            "hello", "", Settings(consent: true, apiKey: "k", baseUrl: "nope"), null,
            out _, out TranslationRouteError endpointError));
        Assert.Equal(TranslationRouteError.EndpointInvalid, endpointError.Code);
    }

    [Fact]
    public void CustomEndpointNeedsNoKeyAndStaysLocal()
    {
        Assert.True(TranslationRouter.TryPrepare(
            "hello", "", Settings(baseUrl: "http://127.0.0.1:11434/v1"), null,
            out TranslationPlan plan, out _));

        Assert.Equal(TranslationEngine.Remote, plan.Engine);
        Assert.Equal("openai-compatible", plan.EngineName);
    }

    [Fact]
    public void OfflineModeNeverFallsBackToCloud()
    {
        var offline = new FakeOffline(installed: false);
        Assert.False(TranslationRouter.TryPrepare(
            "hello", "简体中文", Settings(offline: true, baseUrl: "http://127.0.0.1:1", apiKey: "k", consent: true),
            offline, out _, out TranslationRouteError missing));
        Assert.Equal(TranslationRouteError.OfflinePackMissing, missing.Code);

        Assert.False(TranslationRouter.TryPrepare(
            "hello", "日本語", Settings(offline: true), offline, out _, out TranslationRouteError unsupported));
        Assert.Equal(TranslationRouteError.TargetNotSupported, unsupported.Code);
    }

    [Fact]
    public void OfflinePlanSplitsSentencesAndJoinsWithoutSpaceForChinese()
    {
        var offline = new FakeOffline(installed: true);
        Assert.True(TranslationRouter.TryPrepare(
            "Hello world. Second sentence!", "简体中文", Settings(offline: true), offline,
            out TranslationPlan plan, out _));

        Assert.Equal(TranslationEngine.Offline, plan.Engine);
        Assert.Equal(OfflineDirection.EnZh, plan.Offline!.Direction);
        Assert.Equal(2, plan.Offline.Sentences.Count);
        Assert.Equal("", plan.Offline.Joiner);
    }

    [Fact]
    public void OfflineRejectsExplicitTargetThatConflictsWithSource()
    {
        var offline = new FakeOffline(installed: true);

        // 目标 English + 英文原文：中→英模型会把英文再“翻”成英文，必须拦下
        Assert.False(TranslationRouter.TryPrepare(
            "This is an English sentence.", "English", Settings(offline: true), offline,
            out _, out TranslationRouteError wrongTarget));
        Assert.Equal(TranslationRouteError.SourceLanguageMismatch, wrongTarget.Code);

        // 目标中文 + 中文原文：英→中模型会把中文再“翻”成中文
        Assert.False(TranslationRouter.TryPrepare(
            "这是一段中文文本。", "简体中文", Settings(offline: true), offline,
            out _, out TranslationRouteError wrongSource));
        Assert.Equal(TranslationRouteError.SourceLanguageMismatch, wrongSource.Code);

        // 自动方向不受影响
        Assert.True(TranslationRouter.TryPrepare(
            "This is an English sentence.", "", Settings(offline: true), offline, out _, out _));
        Assert.True(TranslationRouter.TryPrepare(
            "这是一段中文文本。", "", Settings(offline: true), offline, out _, out _));
    }

    [Fact]
    public void EmptyTextIsRejectedBeforeRouting()
    {
        Assert.False(TranslationRouter.TryPrepare(
            "   ", "", Settings(consent: true, apiKey: "k"), null, out _, out TranslationRouteError error));
        Assert.Equal(TranslationRouteError.EmptyText, error.Code);
    }
}

public class TextChunkingTests
{
    [Fact]
    public void SplitsOnLineBoundariesWithoutLosingText()
    {
        string text = string.Join('\n', Enumerable.Range(0, 10).Select(i => $"line {i} " + new string('x', 50)));
        IReadOnlyList<string> chunks = PageTextChunker.Chunk(text, out bool truncated, maxChars: 200);

        Assert.False(truncated);
        Assert.All(chunks, c => Assert.True(c.Length <= 200));
        Assert.Equal(
            text.Replace("\n", "").Replace(" ", ""),
            string.Concat(chunks).Replace("\n", "").Replace(" ", ""));
    }

    [Fact]
    public void StopsAtMaxChunksAndReportsTruncation()
    {
        string text = string.Join('\n', Enumerable.Range(0, 20).Select(i => "paragraph " + i + new string('y', 100)));
        IReadOnlyList<string> chunks = PageTextChunker.Chunk(text, out bool truncated, maxChars: 120, maxChunks: 2);

        Assert.True(truncated);
        Assert.Equal(2, chunks.Count);
    }

    [Fact]
    public void HardSplitsLongLineWithoutBreakingSurrogatePairs()
    {
        string text = new string('z', 150) + "😀" + new string('z', 150);
        IReadOnlyList<string> chunks = PageTextChunker.Chunk(text, out _, maxChars: 100);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, c => Assert.False(char.IsLowSurrogate(c[0])));
        Assert.Contains(chunks, c => c.Contains("😀"));
    }

    [Fact]
    public void MarianSplitterKeepsDecimalsAndAbbreviations()
    {
        IReadOnlyList<string> sentences = MarianText.SplitSentences(
            "Version 1.2 costs 3.14 dollars. Next sentence! 这是中文。");

        Assert.Equal(3, sentences.Count);
        Assert.Contains("3.14", sentences[0]);
        Assert.Equal("这是中文。", sentences[2]);
    }
}

public class OfflineTextCleanerTests
{
    [Theory]
    [InlineData("主机主机", "主机")]
    [InlineData("服务器服务器", "服务器")]
    [InlineData("测试测试测试", "测试")]
    [InlineData("版本版本", "版本")]
    [InlineData("pdf pdf pdf", "pdf")]
    public void CollapsesWholeRepetition(string input, string expected)
    {
        Assert.Equal(expected, OfflineTextCleaner.Clean(input));
    }

    [Theory]
    [InlineData("主机服务器", "主机服务器")]
    [InlineData("渐渐", "渐渐")]
    [InlineData("哈哈", "哈哈")]
    [InlineData("你好世界", "你好世界")]
    public void LeavesNormalTextAlone(string input, string expected)
    {
        Assert.Equal(expected, OfflineTextCleaner.Clean(input));
    }

    [Theory]
    [InlineData("配置 。", "配置。")]
    [InlineData("错误 ！", "错误！")]
    [InlineData("( 中文 )", "(中文)")]
    public void NormalizesPunctuationSpacing(string input, string expected)
    {
        Assert.Equal(expected, OfflineTextCleaner.Clean(input));
    }

    [Theory]
    [InlineData("安安装安装", true)]
    [InlineData("主机主机", true)]
    [InlineData("主机服务器", false)]
    [InlineData("渐渐", false)]
    public void DetectsImmediateBlockRepeat(string input, bool expected)
    {
        Assert.Equal(expected, OfflineTextCleaner.HasImmediateRepeat(input));
    }

    [Theory]
    [InlineData("host", "host.")]
    [InlineData("主机", "主机。")]
    [InlineData("done.", "done.")]
    [InlineData("结束！", "结束！")]
    public void EnsuresTerminalPunctuation(string input, string expected)
    {
        Assert.Equal(expected, OfflineTextCleaner.EnsureTerminalPunctuation(input));
    }
}

public class SettingsNormalizationTests
{
    [Fact]
    public void LoadRepairsOutOfRangeOcrSettingsAndNulls()
    {
        string directory = Path.Combine(Path.GetTempPath(), "pdfdesk-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "settings.json"), """
                {"OcrDpi": 999, "OcrModelProfile": "Huge", "TranslateModel": null, "TranslateBaseUrl": null}
                """);

            AppStateStore store = AppStateStore.Load(directory);

            Assert.Equal(200, store.Settings.OcrDpi);
            Assert.Equal("Tiny", store.Settings.OcrModelProfile);
            Assert.Equal("deepseek-flash", store.Settings.TranslateModel);
            Assert.Equal("", store.Settings.TranslateBaseUrl);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
