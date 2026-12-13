using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class TranslationTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public int RequestCount { get; private set; }
        public List<string> RequestedUrls { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestedUrls.Add(request.RequestUri?.ToString() ?? string.Empty);
            return Task.FromResult(_responder(request));
        }
    }

    [Fact]
    public void DoubleCopyDetector_TriggersOnSecondCopyWithinWindow()
    {
        var detector = new DoubleCopyGestureDetector();
        Assert.False(detector.OnClipboardUpdated(1000, 1, isCtrlOnlyDown: true));
        Assert.True(detector.OnClipboardUpdated(1180, 2, isCtrlOnlyDown: true));
    }

    [Fact]
    public void DoubleCopyDetector_IgnoresSubThresholdRichTextBurstAndStillAcceptsSecondRealCopy()
    {
        var detector = new DoubleCopyGestureDetector();
        Assert.False(detector.OnClipboardUpdated(1000, 10, isCtrlOnlyDown: true));
        // Excel/Word 单次复制连发多种格式，间隔 < 65ms，应保留首次时间并忽略脉冲
        Assert.False(detector.OnClipboardUpdated(1020, 11, isCtrlOnlyDown: true));
        // 真正的第二次 Ctrl+C 在 220ms 后到来，仍应触发
        Assert.True(detector.OnClipboardUpdated(1220, 12, isCtrlOnlyDown: true));
    }

    [Fact]
    public void DoubleCopyDetector_DoesNotTriggerWhenExpiredOrCtrlNotOnlyKey()
    {
        var detector = new DoubleCopyGestureDetector();
        Assert.False(detector.OnClipboardUpdated(1000, 1, isCtrlOnlyDown: true));
        Assert.False(detector.OnClipboardUpdated(1600, 2, isCtrlOnlyDown: true));

        Assert.False(detector.OnClipboardUpdated(2000, 3, isCtrlOnlyDown: false));
        Assert.False(detector.OnClipboardUpdated(2150, 4, isCtrlOnlyDown: true));
    }

    [Fact]
    public void DoubleCopyDetector_SuppressesSelfCopyLoop()
    {
        var detector = new DoubleCopyGestureDetector();
        Assert.False(detector.OnClipboardUpdated(1000, 1, isCtrlOnlyDown: true));
        detector.SuppressSelfCopy(1050);
        Assert.False(detector.OnClipboardUpdated(1150, 2, isCtrlOnlyDown: true));
    }

    [Theory]
    [InlineData("hello", true)]
    [InlineData("桌面围栏", true)]
    [InlineData("123456", false)]
    [InlineData("...", false)]
    [InlineData(@"C:\Users\demo\file.txt", false)]
    [InlineData(@"\\192.168.1.10\share\doc.pdf", false)]
    [InlineData("   ", false)]
    public void IsTranslatableText_FiltersNonTextAndPaths(string input, bool expected)
    {
        bool actual = DoubleCopyGestureDetector.IsTranslatableText(input, out _);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DetectDirection_DetectsChineseAndEnglishProperly()
    {
        var enToZh = TranslationService.DetectDirection("NullReferenceException occurred in FenceManager");
        Assert.Equal("zh-CHS", enToZh.To);
        Assert.Equal("EN", enToZh.SourceLabel);

        var zhToEn = TranslationService.DetectDirection("把当前桌面围栏布局导出为备份");
        Assert.Equal("en", zhToEn.To);
        Assert.Equal("中文", zhToEn.SourceLabel);

        var mixedZhPrimary = TranslationService.DetectDirection("请把 Windows 桌面图标归类到工作区");
        Assert.Equal("en", mixedZhPrimary.To);
    }

    [Theory]
    [InlineData("architecture", true)]
    [InlineData("well-known", true)]
    [InlineData("don't", true)]
    [InlineData("hello world", false)]
    [InlineData("C++", false)]
    [InlineData("中文", false)]
    public void IsSingleEnglishWord_ValidatesWordShape(string input, bool expected)
    {
        Assert.Equal(expected, TranslationService.IsSingleEnglishWord(input));
    }

    [Fact]
    public void TryParseQuickSearchQuery_HandlesExplicitPrefixes()
    {
        Assert.True(TranslationService.TryParseQuickSearchQuery("fy architecture", out string q1, out bool p1));
        Assert.True(p1);
        Assert.Equal("architecture", q1);

        Assert.True(TranslationService.TryParseQuickSearchQuery("TR hello world", out string q2, out bool p2));
        Assert.True(p2);
        Assert.Equal("hello world", q2);

        Assert.True(TranslationService.TryParseQuickSearchQuery("？同步失败", out string q3, out bool p3));
        Assert.True(p3);
        Assert.Equal("同步失败", q3);

        Assert.False(TranslationService.TryParseQuickSearchQuery("readme.md", out string q4, out bool p4));
        Assert.False(p4);
        Assert.Equal("readme.md", q4);
    }

    [Theory]
    [InlineData(null, "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.deepseek.com/v1/", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3", "https://ark.cn-beijing.volces.com/api/v3/chat/completions")]
    [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("https://custom.example/v1/chat/completions", "https://custom.example/v1/chat/completions")]
    public void NormalizeOpenAiEndpoint_FormatsUrlsCorrectly(string? input, string expected)
    {
        Assert.Equal(expected, TranslationService.NormalizeOpenAiEndpoint(input));
    }

    [Fact]
    public void ComputeYoudaoV3Sign_HandlesShortAndLongInputs()
    {
        string shortSign = TranslationService.ComputeYoudaoV3Sign("app1", "sec1", "hello", "salt1", "1700000000");
        Assert.Equal(64, shortSign.Length);

        string longText = new string('a', 25); // 长度 > 20，走 前10 + 长度 + 后10
        string longSign1 = TranslationService.ComputeYoudaoV3Sign("app1", "sec1", longText, "salt1", "1700000000");
        string expectedRaw = "app1" + "aaaaaaaaaa25aaaaaaaaaa" + "salt1" + "1700000000" + "sec1";
        string expectedHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(expectedRaw)));
        Assert.Equal(expectedHex, longSign1);
    }

    [Fact]
    public void BuildTencentTc3Authorization_ProducesDeterministicSignature()
    {
        string auth1 = TranslationService.BuildTencentTc3Authorization("sid", "skey", "{\"SourceText\":\"hi\"}", 1700000000, out string dateUtc);
        string auth2 = TranslationService.BuildTencentTc3Authorization("sid", "skey", "{\"SourceText\":\"hi\"}", 1700000000, out _);
        Assert.Equal("2023-11-14", dateUtc);
        Assert.Equal(auth1, auth2);
        Assert.StartsWith("TC3-HMAC-SHA256 Credential=sid/2023-11-14/tmt/tc3_request, SignedHeaders=content-type;host;x-tc-action, Signature=", auth1);
    }

    [Fact]
    public async Task FreeBuiltIn_FallsBackAcrossChannelsAndAttachesYoudaoDictAndCaches()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("dict.youdao.com/jsonapi", StringComparison.Ordinal))
            {
                return JsonResp("""
                    {
                      "ec": {
                        "word": [{
                          "ukphone": "ˈɑːkɪtektʃə(r)",
                          "usphone": "ˈɑːrkɪtektʃər",
                          "trs": [{ "tr": [{ "l": { "i": ["n. 建筑学；体系结构"] } }] }]
                        }]
                      }
                    }
                    """);
            }
            if (url.Contains("edge.microsoft.com/translate/auth", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (url.Contains("api.mymemory.translated.net", StringComparison.Ordinal))
            {
                return JsonResp("""{"responseData":{"translatedText":"架构"}}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = new TranslationService(handler);
        var settings = new TranslationSettings { Enabled = true, Provider = TranslationProvider.FreeBuiltIn };

        var first = await service.TranslateAsync("architecture", settings);
        Assert.True(first.Success);
        Assert.Equal("架构", first.TranslatedText);
        Assert.Equal("ˈɑːkɪtektʃə(r)", first.UkPhonetic);
        Assert.Equal("ˈɑːrkɪtektʃər", first.UsPhonetic);
        Assert.NotNull(first.DictExplains);
        Assert.Contains("n. 建筑学；体系结构", first.DictExplains);
        Assert.False(first.FromCache);

        int countAfterFirst = handler.RequestCount;
        var second = await service.TranslateAsync("architecture", settings);
        Assert.True(second.Success);
        Assert.True(second.FromCache);
        Assert.Equal("架构", second.TranslatedText);
        Assert.Equal(countAfterFirst, handler.RequestCount);
    }

    [Fact]
    public async Task OpenAiAndYoudaoAndTencent_ParseResponsesProperly()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/chat/completions", StringComparison.Ordinal))
            {
                return JsonResp("""{"choices":[{"message":{"content":"请检查网络连接。"}}]}""");
            }
            if (url.Contains("openapi.youdao.com/api", StringComparison.Ordinal))
            {
                return JsonResp("""{"errorCode":"0","translation":["配置完成"],"basic":{"uk-phonetic":"kənˈfɪɡə","explains":["v. 配置"]}}""");
            }
            if (url.Contains("tmt.tencentcloudapi.com", StringComparison.Ordinal))
            {
                return JsonResp("""{"Response":{"TargetText":"桌面围栏"}}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = new TranslationService(handler);

        var aiSettings = new TranslationSettings
        {
            Enabled = true,
            Provider = TranslationProvider.OpenAiCompatible,
            OpenAiEndpoint = "https://api.deepseek.com/v1",
            OpenAiApiKey = "sk-test",
            OpenAiModel = "deepseek-chat"
        };
        var aiRes = await service.TranslateAsync("Please check the network connection.", aiSettings);
        Assert.True(aiRes.Success);
        Assert.Equal("请检查网络连接。", aiRes.TranslatedText);

        var ydSettings = new TranslationSettings
        {
            Enabled = true,
            Provider = TranslationProvider.YoudaoCloud,
            YoudaoAppKey = "appKey",
            YoudaoAppSecret = "appSecret"
        };
        var ydRes = await service.TranslateAsync("configure this", ydSettings);
        Assert.True(ydRes.Success);
        Assert.Equal("配置完成", ydRes.TranslatedText);
        Assert.Equal("kənˈfɪɡə", ydRes.UkPhonetic);

        var txSettings = new TranslationSettings
        {
            Enabled = true,
            Provider = TranslationProvider.TencentTmt,
            TencentSecretId = "sid",
            TencentSecretKey = "skey"
        };
        var txRes = await service.TranslateAsync("desktop fences", txSettings);
        Assert.True(txRes.Success);
        Assert.Equal("桌面围栏", txRes.TranslatedText);

        // 切换腾讯云 Region 应视为不同缓存键，避免命中旧地域缓存
        int reqBeforeRegionChange = handler.RequestCount;
        txSettings.TencentRegion = "ap-shanghai";
        var txRes2 = await service.TranslateAsync("desktop fences", txSettings);
        Assert.True(txRes2.Success);
        Assert.False(txRes2.FromCache);
        Assert.Equal(reqBeforeRegionChange + 1, handler.RequestCount);
    }

    [Fact]
    public void TranslationSettings_DefaultIsDisabledAndRoundTripsThroughStorage()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string cfgPath = Path.Combine(tempDir, "config.json");
            var storage = new StorageService(cfgPath);
            var fresh = new AppSettings();
            Assert.False(fresh.Translation.Enabled);

            fresh.Translation.Enabled = true;
            fresh.Translation.Provider = TranslationProvider.OpenAiCompatible;
            fresh.Translation.OpenAiModel = "  deepseek-chat  ";
            fresh.Translation.Normalize();
            Assert.Equal("deepseek-chat", fresh.Translation.OpenAiModel);

            storage.SaveNow(fresh);
            var loaded = storage.Load();
            Assert.True(loaded.Translation.Enabled);
            Assert.Equal(TranslationProvider.OpenAiCompatible, loaded.Translation.Provider);
            Assert.Equal("deepseek-chat", loaded.Translation.OpenAiModel);

            // 若 JSON 手工写入 "Translation": null，Load() 也应自动兜底非空默认对象
            File.WriteAllText(cfgPath, """{"SchemaVersion":1,"Translation":null}""", Encoding.UTF8);
            var nullLoaded = storage.Load();
            Assert.NotNull(nullLoaded.Translation);
            Assert.False(nullLoaded.Translation.Enabled);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static HttpResponseMessage JsonResp(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };
}
