using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 随手译单次查询结果（含词典音标、简明词性与主译文）。
/// </summary>
public sealed record TranslationResult(
    bool Success,
    string SourceText,
    string TranslatedText,
    string SourceLangLabel,
    string TargetLangLabel,
    string ProviderBadge,
    string? UkPhonetic = null,
    string? UsPhonetic = null,
    IReadOnlyList<string>? DictExplains = null,
    string? ErrorMessage = null,
    bool FromCache = false);

internal sealed record BriefDictEntry(
    string? UkPhonetic,
    string? UsPhonetic,
    IReadOnlyList<string> Explains);

/// <summary>
/// 超轻量多通道翻译与词典服务：
/// 1. 严格懒加载 HttpClient（未启用随手译前绝不触发 System.Net.Http 加载）；
/// 2. 256 条内存 LRU 缓存，避免重复翻译产生网络请求；
/// 3. 支持免配置免费多级回退通道 + OpenAI 兼容 / 有道智云 v3 / 腾讯云机器翻译 TMT。
/// </summary>
public sealed class TranslationService : IDisposable
{
    public const int MaxCacheEntries = 256;
    private const int MaxDictExplains = 5;
    private const int EdgeTokenTtlSeconds = 420; // 7 分钟

    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan BriefDictTimeout = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan FreeChannelTimeout = TimeSpan.FromSeconds(6);

    private sealed record EdgeTokenState(string Token, long ExpiresTickMs);

    private readonly record struct TranslationCacheKey(
        TranslationProvider Provider,
        string Discriminator,
        string TargetLang,
        string Text);

    private readonly HttpMessageHandler? _customHandler;
    private readonly Lock _httpLock = new();
    private readonly Lock _cacheLock = new();
    private readonly SemaphoreSlim _edgeTokenLock = new(1, 1);
    private readonly Dictionary<TranslationCacheKey, LinkedListNode<(TranslationCacheKey Key, TranslationResult Value)>> _cacheMap = new();
    private readonly LinkedList<(TranslationCacheKey Key, TranslationResult Value)> _cacheLru = new();

    private HttpClient? _httpClient;
    private volatile EdgeTokenState? _edgeTokenState;
    private volatile bool _disposed;

    public TranslationService(HttpMessageHandler? customHandler = null)
    {
        _customHandler = customHandler;
    }

    /// <summary>
    /// 根据文本中 CJK 与拉丁字母比例自动判定互译方向。
    /// </summary>
    public static (string From, string To, string SourceLabel, string TargetLabel) DetectDirection(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return ("auto", "zh-CHS", "外文", "中文");

        int cjkCount = 0;
        int latinCount = 0;
        bool hasNonAscii = false;

        foreach (char c in text)
        {
            if (c >= '\u4E00' && c <= '\u9FFF')
            {
                cjkCount++;
                hasNonAscii = true;
            }
            else if (char.IsAsciiLetter(c))
            {
                latinCount++;
            }
            else if (c > 0x7F)
            {
                hasNonAscii = true;
            }
        }

        int letterTotal = cjkCount + latinCount;
        bool isChinesePrimary = cjkCount > 0 &&
            (latinCount == 0 || (cjkCount >= 2 && cjkCount * 100 >= letterTotal * 15));

        if (isChinesePrimary)
            return ("zh-CHS", "en", "中文", "EN");

        string srcLabel = !hasNonAscii && latinCount > 0 ? "EN" : "外文";
        return ("auto", "zh-CHS", srcLabel, "中文");
    }

    /// <summary>
    /// 判断是否为单个英文单词或连字符复合词（用于决定是否拉取英/美音标与简明词典释义）。
    /// </summary>
    public static bool IsSingleEnglishWord(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string s = text.Trim();
        if (s.Length is < 1 or > 45)
            return false;

        bool hasLetter = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsAsciiLetter(c))
            {
                hasLetter = true;
                continue;
            }

            if ((c == '-' || c == '\'') && i > 0 && i < s.Length - 1)
                continue;

            return false;
        }

        return hasLetter;
    }

    /// <summary>
    /// 解析跨围栏快搜中的翻译前缀（fy / tr / ? / ？）。
    /// </summary>
    public static bool TryParseQuickSearchQuery(string? rawQuery, out string textToTranslate, out bool isExplicitPrefix)
    {
        textToTranslate = string.Empty;
        isExplicitPrefix = false;

        if (string.IsNullOrWhiteSpace(rawQuery))
            return false;

        string trimmed = rawQuery.Trim();
        if (trimmed.StartsWith("fy ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("tr ", StringComparison.OrdinalIgnoreCase))
        {
            isExplicitPrefix = true;
            textToTranslate = trimmed[3..].Trim();
            return true;
        }

        if (trimmed.StartsWith('？'))
        {
            isExplicitPrefix = true;
            textToTranslate = trimmed[1..].Trim();
            return true;
        }

        if (trimmed.StartsWith('?'))
        {
            isExplicitPrefix = true;
            textToTranslate = trimmed[1..].Trim();
            return true;
        }

        textToTranslate = trimmed;
        return false;
    }

    /// <summary>
    /// 规范化 OpenAI 兼容接口地址，自动补全 /v1/chat/completions。
    /// </summary>
    public static string NormalizeOpenAiEndpoint(string? endpoint)
    {
        string raw = string.IsNullOrWhiteSpace(endpoint)
            ? TranslationSettings.DefaultOpenAiEndpoint
            : endpoint.Trim();

        raw = raw.TrimEnd('/');
        if (raw.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return raw;

        if (raw.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
            raw.EndsWith("/api/v3", StringComparison.OrdinalIgnoreCase))
        {
            return raw + "/chat/completions";
        }

        return raw + "/v1/chat/completions";
    }

    /// <summary>
    /// 有道智云 API v3 SHA256 签名计算。
    /// </summary>
    public static string ComputeYoudaoV3Sign(string appKey, string appSecret, string q, string salt, string curtime)
    {
        string input = q.Length <= 20
            ? q
            : string.Concat(q.AsSpan(0, 10), q.Length.ToString(CultureInfo.InvariantCulture), q.AsSpan(q.Length - 10));
        string raw = appKey + input + salt + curtime + appSecret;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// 腾讯云 API v3 TC3-HMAC-SHA256 签名头计算。
    /// </summary>
    public static string BuildTencentTc3Authorization(
        string secretId,
        string secretKey,
        string payloadJson,
        long timestampSeconds,
        out string dateUtc)
    {
        const string service = "tmt";
        const string host = "tmt.tencentcloudapi.com";
        const string action = "texttranslate";
        const string contentType = "application/json; charset=utf-8";

        dateUtc = DateTimeOffset.FromUnixTimeSeconds(timestampSeconds).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        string hashedPayload = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)));
        string canonicalHeaders = $"content-type:{contentType}\nhost:{host}\nx-tc-action:{action}\n";
        const string signedHeaders = "content-type;host;x-tc-action";
        string canonicalRequest = $"POST\n/\n\n{canonicalHeaders}\n{signedHeaders}\n{hashedPayload}";

        string credentialScope = $"{dateUtc}/{service}/tc3_request";
        string hashedCanonicalRequest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));
        string stringToSign = $"TC3-HMAC-SHA256\n{timestampSeconds}\n{credentialScope}\n{hashedCanonicalRequest}";

        byte[] secretDate = HmacSha256(Encoding.UTF8.GetBytes("TC3" + secretKey), Encoding.UTF8.GetBytes(dateUtc));
        byte[] secretService = HmacSha256(secretDate, Encoding.UTF8.GetBytes(service));
        byte[] secretSigning = HmacSha256(secretService, Encoding.UTF8.GetBytes("tc3_request"));
        string signature = Convert.ToHexStringLower(HmacSha256(secretSigning, Encoding.UTF8.GetBytes(stringToSign)));

        return $"TC3-HMAC-SHA256 Credential={secretId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";
    }

    private static byte[] HmacSha256(byte[] key, byte[] data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(data);
    }

    private HttpClient GetOrCreateHttpClient()
    {
        lock (_httpLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_httpClient != null)
                return _httpClient;

            HttpMessageHandler handler = _customHandler ?? new SocketsHttpHandler
            {
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                ConnectTimeout = TimeSpan.FromSeconds(5),
                MaxConnectionsPerServer = 2,
                AutomaticDecompression = DecompressionMethods.All
            };

            var client = new HttpClient(handler, disposeHandler: _customHandler == null)
            {
                Timeout = NetworkTimeout
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            _httpClient = client;
            return _httpClient;
        }
    }

    public async Task<TranslationResult> TranslateAsync(
        string? rawText,
        TranslationSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string text = (rawText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text))
        {
            return new TranslationResult(
                false, string.Empty, string.Empty, "自动", "中文", "随手译",
                ErrorMessage: "请输入或复制需要翻译的内容");
        }

        if (text.Length > DoubleCopyGestureDetector.MaxTextLength)
            text = text[..DoubleCopyGestureDetector.MaxTextLength];

        var direction = DetectDirection(text);
        var cacheKey = BuildCacheKey(settings, direction.To, text);
        if (TryGetFromCache(cacheKey, out var cached))
        {
            return cached with { FromCache = true };
        }

        TranslationResult result = settings.Provider switch
        {
            TranslationProvider.OpenAiCompatible => await TranslateOpenAiAsync(text, direction, settings, cancellationToken).ConfigureAwait(false),
            TranslationProvider.YoudaoCloud => await TranslateYoudaoCloudAsync(text, direction, settings, cancellationToken).ConfigureAwait(false),
            TranslationProvider.TencentTmt => await TranslateTencentTmtAsync(text, direction, settings, cancellationToken).ConfigureAwait(false),
            _ => await TranslateFreeBuiltInAsync(text, direction, cancellationToken).ConfigureAwait(false)
        };

        if (result.Success && !string.IsNullOrWhiteSpace(result.TranslatedText))
        {
            PutCache(cacheKey, result);
        }

        return result;
    }

    private static TranslationCacheKey BuildCacheKey(TranslationSettings s, string toLang, string text)
    {
        string discriminator = s.Provider switch
        {
            TranslationProvider.OpenAiCompatible =>
                $"{NormalizeOpenAiEndpoint(s.OpenAiEndpoint)}\0{(string.IsNullOrWhiteSpace(s.OpenAiModel) ? TranslationSettings.DefaultOpenAiModel : s.OpenAiModel.Trim())}",
            TranslationProvider.YoudaoCloud => s.YoudaoAppKey.Trim(),
            TranslationProvider.TencentTmt =>
                $"{s.TencentSecretId.Trim()}\0{(string.IsNullOrWhiteSpace(s.TencentRegion) ? TranslationSettings.DefaultTencentRegion : s.TencentRegion.Trim())}",
            _ => "free"
        };
        return new TranslationCacheKey(s.Provider, discriminator, toLang, text);
    }

    private bool TryGetFromCache(TranslationCacheKey key, out TranslationResult value)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                _cacheLru.Remove(node);
                _cacheLru.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    private void PutCache(TranslationCacheKey key, TranslationResult value)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                _cacheLru.Remove(existing);
                existing.Value = (key, value);
                _cacheLru.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(TranslationCacheKey Key, TranslationResult Value)>((key, value));
            _cacheLru.AddFirst(node);
            _cacheMap[key] = node;

            while (_cacheMap.Count > MaxCacheEntries && _cacheLru.Last is { } oldest)
            {
                _cacheLru.RemoveLast();
                _cacheMap.Remove(oldest.Value.Key);
            }
        }
    }

    private async Task<TranslationResult> TranslateFreeBuiltInAsync(
        string text,
        (string From, string To, string SourceLabel, string TargetLabel) dir,
        CancellationToken ct)
    {
        bool lookupDict = dir.To != "en" && IsSingleEnglishWord(text);
        Task<BriefDictEntry?>? dictTask = lookupDict
            ? LookupYoudaoBriefDictAsync(text, ct)
            : null;

        string? translated = null;
        string? channelBadge = null;

        // 1. Edge 免费翻译通道（国内直连最快）
        translated = await TryEdgeTranslateAsync(text, dir.To, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(translated))
        {
            channelBadge = "免配 · Edge";
        }
        else
        {
            // 2. MyMemory 公共免密通道
            translated = await TryMyMemoryTranslateAsync(text, dir.To, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(translated))
            {
                channelBadge = "免配 · MyMemory";
            }
            else
            {
                // 3. Google GTX 免密通道
                translated = await TryGoogleGtxTranslateAsync(text, dir.To, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(translated))
                {
                    channelBadge = "免配 · Google";
                }
            }
        }

        BriefDictEntry? dict = dictTask != null
            ? await dictTask.ConfigureAwait(false)
            : null;

        if (string.IsNullOrWhiteSpace(translated) && dict is { Explains.Count: > 0 })
        {
            translated = dict.Explains[0];
            channelBadge = "有道词典";
        }

        if (string.IsNullOrWhiteSpace(translated))
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "免配直连",
                ErrorMessage: "免费公共通道暂时不可达，请检查网络或改配自有 API Key");
        }

        string badge = dict is { Explains.Count: > 0 } && channelBadge != "有道词典"
            ? $"词典 + {channelBadge}"
            : channelBadge ?? "免配直连";

        return new TranslationResult(
            true,
            text,
            translated.Trim(),
            dir.SourceLabel,
            dir.TargetLabel,
            badge,
            dict?.UkPhonetic,
            dict?.UsPhonetic,
            dict?.Explains);
    }

    private async Task<string?> TryEdgeTranslateAsync(string text, string toLang, CancellationToken ct)
    {
        string target = toLang == "en" ? "en" : "zh-Hans";
        EdgeTokenState? failedToken = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                EdgeTokenState? tokenState = await GetEdgeAuthTokenAsync(failedToken, ct).ConfigureAwait(false);
                if (tokenState == null)
                    return null;

                var client = GetOrCreateHttpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(FreeChannelTimeout);

                string url = $"https://api-edge.cognitive.microsofttranslator.com/translate?api-version=3.0&to={target}&includeSentenceLength=false";
                string payload = JsonSerializer.Serialize(new[] { new { Text = text } });

                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenState.Token);

                using var resp = await client.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    failedToken = tokenState;
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                    return null;

                string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    var first = doc.RootElement[0];
                    if (first.TryGetProperty("translations", out var translations) &&
                        translations.ValueKind == JsonValueKind.Array &&
                        translations.GetArrayLength() > 0 &&
                        translations[0].TryGetProperty("text", out var txt))
                    {
                        return txt.GetString();
                    }
                }
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private async Task<EdgeTokenState?> GetEdgeAuthTokenAsync(EdgeTokenState? staleToken, CancellationToken ct)
    {
        long now = Environment.TickCount64;
        EdgeTokenState? cached = _edgeTokenState;
        if (staleToken == null && cached != null && now < cached.ExpiresTickMs)
            return cached;

        await _edgeTokenLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = Environment.TickCount64;
            cached = _edgeTokenState;
            if (cached != null && now < cached.ExpiresTickMs && !ReferenceEquals(cached, staleToken))
                return cached;

            if (ReferenceEquals(cached, staleToken))
                _edgeTokenState = null;

            var client = GetOrCreateHttpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(FreeChannelTimeout);

            using var resp = await client.GetAsync("https://edge.microsoft.com/translate/auth", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string token = (await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false)).Trim();
            if (string.IsNullOrEmpty(token))
                return null;

            var fresh = new EdgeTokenState(token, Environment.TickCount64 + EdgeTokenTtlSeconds * 1000L);
            _edgeTokenState = fresh;
            return fresh;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (!_disposed)
            {
                try
                {
                    _edgeTokenLock.Release();
                }
                catch (ObjectDisposedException)
                {
                    // 并发释放时忽略锁已销毁异常
                }
            }
        }
    }

    private async Task<string?> TryMyMemoryTranslateAsync(string text, string toLang, CancellationToken ct)
    {
        try
        {
            var client = GetOrCreateHttpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(FreeChannelTimeout);

            string langPair = toLang == "en" ? "zh-CN|en" : "en|zh-CN";
            string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString(langPair)}";
            using var resp = await client.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("responseData", out var data) &&
                data.TryGetProperty("translatedText", out var translatedProp))
            {
                string? result = translatedProp.GetString();
                if (!string.IsNullOrWhiteSpace(result) &&
                    !result.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
                {
                    return result;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 回退下一通道
        }
        return null;
    }

    private async Task<string?> TryGoogleGtxTranslateAsync(string text, string toLang, CancellationToken ct)
    {
        try
        {
            var client = GetOrCreateHttpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(FreeChannelTimeout);

            string tl = toLang == "en" ? "en" : "zh-CN";
            string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={tl}&dt=t&q={Uri.EscapeDataString(text)}";
            using var resp = await client.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return null;

            var segments = doc.RootElement[0];
            if (segments.ValueKind != JsonValueKind.Array)
                return null;

            var sb = new StringBuilder();
            foreach (var seg in segments.EnumerateArray())
            {
                if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 &&
                    seg[0].ValueKind == JsonValueKind.String)
                {
                    sb.Append(seg[0].GetString());
                }
            }

            string result = sb.ToString().Trim();
            return string.IsNullOrEmpty(result) ? null : result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<BriefDictEntry?> LookupYoudaoBriefDictAsync(string word, CancellationToken ct)
    {
        try
        {
            var client = GetOrCreateHttpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(BriefDictTimeout);

            string jsonApiUrl = $"https://dict.youdao.com/jsonapi?xmlVersion=5.1&jsonversion=2&q={Uri.EscapeDataString(word)}&dicts=%7B%22count%22%3A1%2C%22dicts%22%3A%5B%5B%22ec%22%5D%5D%7D";
            using var resp = await client.GetAsync(jsonApiUrl, cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var parsed = ParseYoudaoJsonApi(body);
                if (parsed != null)
                    return parsed;
            }

            // 轻量 suggest 兜底
            string suggestUrl = $"https://dict.youdao.com/suggest?num=1&ver=3.0&doctype=json&cache=false&le=en&q={Uri.EscapeDataString(word)}";
            using var suggestResp = await client.GetAsync(suggestUrl, cts.Token).ConfigureAwait(false);
            if (suggestResp.IsSuccessStatusCode)
            {
                string suggestBody = await suggestResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                return ParseYoudaoSuggest(suggestBody);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 词典仅做增强展示，失败时静默忽略
        }
        return null;
    }

    internal static BriefDictEntry? ParseYoudaoJsonApi(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ec", out var ec) ||
                !ec.TryGetProperty("word", out var wordArr) ||
                wordArr.ValueKind != JsonValueKind.Array ||
                wordArr.GetArrayLength() == 0)
            {
                return null;
            }

            var first = wordArr[0];
            string? uk = first.TryGetProperty("ukphone", out var ukProp) ? ukProp.GetString() : null;
            string? us = first.TryGetProperty("usphone", out var usProp) ? usProp.GetString() : null;

            var explains = new List<string>(MaxDictExplains);
            if (first.TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array)
            {
                foreach (var trNode in trs.EnumerateArray())
                {
                    if (explains.Count >= MaxDictExplains) break;
                    if (trNode.TryGetProperty("tr", out var innerTr) &&
                        innerTr.ValueKind == JsonValueKind.Array &&
                        innerTr.GetArrayLength() > 0 &&
                        innerTr[0].TryGetProperty("l", out var lObj) &&
                        lObj.TryGetProperty("i", out var iArr) &&
                        iArr.ValueKind == JsonValueKind.Array)
                    {
                        var parts = new List<string>();
                        foreach (var item in iArr.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String)
                            {
                                string? s = item.GetString();
                                if (!string.IsNullOrWhiteSpace(s))
                                    parts.Add(s.Trim());
                            }
                        }
                        if (parts.Count > 0)
                            explains.Add(string.Join(" ", parts));
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(uk) && string.IsNullOrWhiteSpace(us) && explains.Count == 0)
                return null;

            return new BriefDictEntry(
                string.IsNullOrWhiteSpace(uk) ? null : uk.Trim(),
                string.IsNullOrWhiteSpace(us) ? null : us.Trim(),
                explains);
        }
        catch
        {
            return null;
        }
    }

    private static BriefDictEntry? ParseYoudaoSuggest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("entries", out var entries) &&
                entries.ValueKind == JsonValueKind.Array &&
                entries.GetArrayLength() > 0 &&
                entries[0].TryGetProperty("explain", out var expProp))
            {
                string? explain = expProp.GetString();
                if (!string.IsNullOrWhiteSpace(explain))
                    return new BriefDictEntry(null, null, [explain.Trim()]);
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }

    private async Task<TranslationResult> TranslateOpenAiAsync(
        string text,
        (string From, string To, string SourceLabel, string TargetLabel) dir,
        TranslationSettings settings,
        CancellationToken ct)
    {
        string url = NormalizeOpenAiEndpoint(settings.OpenAiEndpoint);
        bool isLocalHost = IsLocalEndpoint(url);
        if (!isLocalHost && string.IsNullOrWhiteSpace(settings.OpenAiApiKey))
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "OpenAI",
                ErrorMessage: "请先在「设置 → 随手译」填写 API Key，或切换为免配置免费通道");
        }

        Task<BriefDictEntry?>? dictTask = dir.To != "en" && IsSingleEnglishWord(text)
            ? LookupYoudaoBriefDictAsync(text, ct)
            : null;

        try
        {
            var client = GetOrCreateHttpClient();
            string systemPrompt = dir.To == "en"
                ? "你是专业简练的中英互译引擎。请将用户输入准确地道地翻译为英文。只输出译文正文，不要输出解释、思考过程或多余引号。"
                : "你是专业简练的中英互译引擎。请将用户输入准确流畅地翻译为简体中文。只输出译文正文，不要输出解释、思考过程或多余引号。";

            var bodyObj = new
            {
                model = string.IsNullOrWhiteSpace(settings.OpenAiModel)
                    ? TranslationSettings.DefaultOpenAiModel
                    : settings.OpenAiModel.Trim(),
                temperature = 0.2,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = text }
                }
            };

            string json = JsonSerializer.Serialize(bodyObj);
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(settings.OpenAiApiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.OpenAiApiKey.Trim());
            }

            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            string respBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                string errDetail = ExtractOpenAiError(respBody) ?? $"HTTP {(int)resp.StatusCode}";
                return new TranslationResult(
                    false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "OpenAI",
                    ErrorMessage: $"大模型接口错误：{errDetail}");
            }

            using var doc = JsonDocument.Parse(respBody);
            string? output = null;
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                output = content.GetString()?.Trim();
            }

            if (string.IsNullOrWhiteSpace(output))
            {
                return new TranslationResult(
                    false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "OpenAI",
                    ErrorMessage: "接口返回为空，请检查模型名称是否正确");
            }

            BriefDictEntry? dict = dictTask != null ? await dictTask.ConfigureAwait(false) : null;
            return new TranslationResult(
                true,
                text,
                output,
                dir.SourceLabel,
                dir.TargetLabel,
                string.IsNullOrWhiteSpace(settings.OpenAiModel) ? "OpenAI" : settings.OpenAiModel,
                dict?.UkPhonetic,
                dict?.UsPhonetic,
                dict?.Explains);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "OpenAI",
                ErrorMessage: $"请求失败：{ex.Message}");
        }
    }

    private async Task<TranslationResult> TranslateYoudaoCloudAsync(
        string text,
        (string From, string To, string SourceLabel, string TargetLabel) dir,
        TranslationSettings settings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.YoudaoAppKey) ||
            string.IsNullOrWhiteSpace(settings.YoudaoAppSecret))
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "有道智云",
                ErrorMessage: "请先在「设置 → 随手译」填写有道智云 appKey 与 appSecret");
        }

        try
        {
            var client = GetOrCreateHttpClient();
            string salt = Guid.NewGuid().ToString("N");
            string curtime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            string appKey = settings.YoudaoAppKey.Trim();
            string appSecret = settings.YoudaoAppSecret.Trim();
            string sign = ComputeYoudaoV3Sign(appKey, appSecret, text, salt, curtime);

            var form = new Dictionary<string, string>
            {
                ["q"] = text,
                ["from"] = dir.From,
                ["to"] = dir.To,
                ["appKey"] = appKey,
                ["salt"] = salt,
                ["sign"] = sign,
                ["signType"] = "v3",
                ["curtime"] = curtime
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://openapi.youdao.com/api")
            {
                Content = new FormUrlEncodedContent(form)
            };
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode && !body.TrimStart().StartsWith('{'))
            {
                return new TranslationResult(
                    false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "有道智云",
                    ErrorMessage: $"有道智云接口错误：HTTP {(int)resp.StatusCode}");
            }

            using var doc = JsonDocument.Parse(body);
            string? errCode = doc.RootElement.TryGetProperty("errorCode", out var codeProp)
                ? codeProp.GetString()
                : null;
            if (!string.Equals(errCode, "0", StringComparison.Ordinal))
            {
                return new TranslationResult(
                    false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "有道智云",
                    ErrorMessage: FormatYoudaoError(errCode));
            }

            string translated = string.Empty;
            if (doc.RootElement.TryGetProperty("translation", out var transArr) &&
                transArr.ValueKind == JsonValueKind.Array &&
                transArr.GetArrayLength() > 0)
            {
                var lines = new List<string>();
                foreach (var item in transArr.EnumerateArray())
                {
                    string? s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                        lines.Add(s.Trim());
                }
                translated = string.Join(Environment.NewLine, lines);
            }

            string? uk = null;
            string? us = null;
            List<string>? explains = null;
            if (doc.RootElement.TryGetProperty("basic", out var basic) && basic.ValueKind == JsonValueKind.Object)
            {
                uk = basic.TryGetProperty("uk-phonetic", out var ukP) ? ukP.GetString() : null;
                us = basic.TryGetProperty("us-phonetic", out var usP) ? usP.GetString() : null;
                if (basic.TryGetProperty("explains", out var expArr) && expArr.ValueKind == JsonValueKind.Array)
                {
                    explains = new List<string>(MaxDictExplains);
                    foreach (var exp in expArr.EnumerateArray())
                    {
                        if (explains.Count >= MaxDictExplains) break;
                        string? s = exp.GetString();
                        if (!string.IsNullOrWhiteSpace(s))
                            explains.Add(s.Trim());
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(translated))
            {
                return new TranslationResult(
                    false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "有道智云",
                    ErrorMessage: "有道智云未返回有效译文");
            }

            return new TranslationResult(
                true, text, translated, dir.SourceLabel, dir.TargetLabel, "有道智云",
                string.IsNullOrWhiteSpace(uk) ? null : uk.Trim(),
                string.IsNullOrWhiteSpace(us) ? null : us.Trim(),
                explains);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "有道智云",
                ErrorMessage: $"有道请求失败：{ex.Message}");
        }
    }

    private async Task<TranslationResult> TranslateTencentTmtAsync(
        string text,
        (string From, string To, string SourceLabel, string TargetLabel) dir,
        TranslationSettings settings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.TencentSecretId) ||
            string.IsNullOrWhiteSpace(settings.TencentSecretKey))
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "腾讯翻译",
                ErrorMessage: "请先在「设置 → 随手译」填写腾讯云 SecretId 与 SecretKey");
        }

        Task<BriefDictEntry?>? dictTask = dir.To != "en" && IsSingleEnglishWord(text)
            ? LookupYoudaoBriefDictAsync(text, ct)
            : null;

        try
        {
            var client = GetOrCreateHttpClient();
            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string payloadJson = JsonSerializer.Serialize(new
            {
                SourceText = text,
                Source = "auto",
                Target = dir.To == "en" ? "en" : "zh",
                ProjectId = 0
            });

            string auth = BuildTencentTc3Authorization(
                settings.TencentSecretId.Trim(),
                settings.TencentSecretKey.Trim(),
                payloadJson,
                timestamp,
                out _);

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://tmt.tencentcloudapi.com/")
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            // Content-Type header must match TC3 signed header exactly
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            req.Headers.TryAddWithoutValidation("Authorization", auth);
            req.Headers.TryAddWithoutValidation("X-TC-Action", "TextTranslate");
            req.Headers.TryAddWithoutValidation("X-TC-Version", "2018-03-21");
            req.Headers.TryAddWithoutValidation("X-TC-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation("X-TC-Region",
                string.IsNullOrWhiteSpace(settings.TencentRegion) ? TranslationSettings.DefaultTencentRegion : settings.TencentRegion.Trim());

            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode && !body.TrimStart().StartsWith('{'))
            {
                return new TranslationResult(
                    false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "腾讯翻译",
                    ErrorMessage: $"腾讯翻译接口错误：HTTP {(int)resp.StatusCode}");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("Response", out var responseNode))
            {
                if (responseNode.TryGetProperty("Error", out var errNode))
                {
                    string? msg = errNode.TryGetProperty("Message", out var mProp) ? mProp.GetString() : null;
                    string? code = errNode.TryGetProperty("Code", out var cProp) ? cProp.GetString() : null;
                    return new TranslationResult(
                        false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "腾讯翻译",
                        ErrorMessage: $"腾讯翻译错误 ({code})：{msg}");
                }

                if (responseNode.TryGetProperty("TargetText", out var targetProp))
                {
                    string? translated = targetProp.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(translated))
                    {
                        BriefDictEntry? dict = dictTask != null ? await dictTask.ConfigureAwait(false) : null;
                        return new TranslationResult(
                            true, text, translated, dir.SourceLabel, dir.TargetLabel, "腾讯翻译",
                            dict?.UkPhonetic, dict?.UsPhonetic, dict?.Explains);
                    }
                }
            }

            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "腾讯翻译",
                ErrorMessage: "腾讯翻译未返回有效译文");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TranslationResult(
                false, text, string.Empty, dir.SourceLabel, dir.TargetLabel, "腾讯翻译",
                ErrorMessage: $"腾讯翻译请求失败：{ex.Message}");
        }
    }

    private static bool IsLocalEndpoint(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));

    private static string? ExtractOpenAiError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString();
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }

    private static string FormatYoudaoError(string? code) => code switch
    {
        "108" => "有道智云错误 (108)：appKey 无效",
        "202" => "有道智云错误 (202)：签名检验失败，请检查 appSecret",
        "401" => "有道智云错误 (401)：账户已欠费或额度耗尽",
        "411" => "有道智云错误 (411)：访问频率受限，请稍后再试",
        _ => $"有道智云错误 (errorCode={code ?? "unknown"})"
    };

    public void Dispose()
    {
        lock (_httpLock)
        {
            if (_disposed) return;
            _disposed = true;
            _httpClient?.Dispose();
            _httpClient = null;
        }
        _edgeTokenState = null;
        _edgeTokenLock.Dispose();
        lock (_cacheLock)
        {
            _cacheMap.Clear();
            _cacheLru.Clear();
        }
    }
}
