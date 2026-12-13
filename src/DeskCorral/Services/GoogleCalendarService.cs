using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace DeskCorral.Services;

public enum GoogleCalendarState
{
    /// <summary>还没填 OAuth 客户端 ID。</summary>
    NotConfigured,
    /// <summary>已填客户端，未授权。</summary>
    Disconnected,
    /// <summary>浏览器授权进行中。</summary>
    Connecting,
    Connected,
    /// <summary>刷新令牌被撤销或过期，需要重新授权。</summary>
    NeedsReconnect
}

public sealed class GoogleCalendarException(string message, string? actionUrl = null) : Exception(message)
{
    /// <summary>用户可自行处理的页面（如 Cloud 控制台的 API 启用页），只会是 https 地址。</summary>
    public string? ActionUrl { get; } = actionUrl;
}

/// <summary>
/// Google 日历同步服务（日程围栏的数据源）。
/// <list type="bullet">
/// <item>严格懒加载：只有桌面上有日程围栏或用户在设置里操作时才会创建本服务与 HttpClient</item>
/// <item>OAuth 桌面应用流程：本机回环 + PKCE；刷新令牌经 DPAPI 加密落盘，访问令牌只在内存</item>
/// <item>日程只缓存在内存（今天起 15 天），不写入磁盘</item>
/// <item>写操作只有“新建日程”，不提供删除或修改既有日程</item>
/// </list>
/// 所有网络请求在线程池执行；<see cref="Changed"/> 事件回到构造时的 UI 同步上下文触发。
/// </summary>
public sealed class GoogleCalendarService : IDisposable
{
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AuthorizationTimeout = TimeSpan.FromMinutes(5);
    private const int MaxPages = 4;
    private const int MaxCalendars = 25;

    private readonly GoogleCalendarCredentialStore _store;
    private readonly HttpMessageHandler? _customHandler;
    private readonly SynchronizationContext? _syncContext;
    private readonly object _httpLock = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    private HttpClient? _httpClient;
    private GoogleCalendarCredentials _credentials;
    private string? _accessToken;
    private DateTime _accessTokenExpiresUtc;
    private CancellationTokenSource? _connectCts;
    private IReadOnlyList<AgendaEvent> _events = [];
    private IReadOnlyList<GoogleCalendarInfo> _calendars = [];
    private volatile bool _disposed;

    public GoogleCalendarService(string configDirectory, HttpMessageHandler? customHandler = null)
    {
        _store = new GoogleCalendarCredentialStore(configDirectory);
        _customHandler = customHandler;
        _syncContext = SynchronizationContext.Current;
        _credentials = _store.Load();
        State = ComputeIdleState();
    }

    public event Action? Changed;

    public GoogleCalendarState State { get; private set; }
    public string? LastError
    {
        get => _lastError;
        private set
        {
            _lastError = value;
            LastErrorActionUrl = null;
        }
    }
    private string? _lastError;

    /// <summary>最近一次错误附带的处理页面（目前只有“启用 Google Calendar API”）。</summary>
    public string? LastErrorActionUrl { get; private set; }
    public DateTime? LastSyncLocal { get; private set; }
    public bool IsSyncing { get; private set; }
    public string? AccountEmail => _credentials.AccountEmail;
    public string ClientId => _credentials.ClientId;
    public bool HasClientSecret => !string.IsNullOrEmpty(_credentials.ClientSecret);
    public bool IsConnected => State == GoogleCalendarState.Connected;
    public IReadOnlyList<AgendaEvent> Events => _events;
    public IReadOnlyList<GoogleCalendarInfo> Calendars => _calendars;

    private GoogleCalendarState ComputeIdleState()
    {
        if (!_credentials.HasClient) return GoogleCalendarState.NotConfigured;
        return _credentials.HasRefreshToken ? GoogleCalendarState.Connected : GoogleCalendarState.Disconnected;
    }

    /// <summary>
    /// 保存 OAuth 客户端。换了客户端 ID 时旧令牌随之作废，需要重新授权。
    /// </summary>
    public void SetClientCredentials(string clientId, string clientSecret)
    {
        string id = (clientId ?? string.Empty).Trim();
        string secret = (clientSecret ?? string.Empty).Trim();
        if (id == _credentials.ClientId && secret == _credentials.ClientSecret)
            return;

        bool clientChanged = id != _credentials.ClientId;
        _credentials.ClientId = id;
        _credentials.ClientSecret = secret;
        if (clientChanged)
        {
            _credentials.RefreshToken = null;
            _credentials.AccountEmail = null;
            ClearSession();
        }
        PersistCredentials();
        if (State != GoogleCalendarState.Connecting)
            State = ComputeIdleState();
        RaiseChanged();
    }

    /// <summary>
    /// 打开系统浏览器让用户登录并授权；成功后立即同步一次。返回是否连接成功。
    /// </summary>
    public async Task<bool> ConnectAsync(IReadOnlyCollection<string>? calendarIds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_credentials.HasClient)
        {
            LastError = "请先填写 OAuth 客户端 ID";
            RaiseChanged();
            return false;
        }

        _connectCts?.Cancel();
        var cts = new CancellationTokenSource(AuthorizationTimeout);
        _connectCts = cts;
        State = GoogleCalendarState.Connecting;
        LastError = null;
        RaiseChanged();

        try
        {
            using var receiver = new LoopbackAuthReceiver();
            string verifier = GoogleOAuth.CreateCodeVerifier();
            string state = GoogleOAuth.CreateState();
            string url = GoogleOAuth.BuildAuthorizationUrl(
                _credentials.ClientId, receiver.RedirectUri, GoogleOAuth.ComputeCodeChallenge(verifier), state);
            OpenInBrowser(url);

            var redirect = await receiver.WaitForRedirectAsync(cts.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(redirect.Error))
                throw new GoogleCalendarException(redirect.Error == "access_denied" ? "你在浏览器里取消了授权" : $"授权失败：{redirect.Error}");
            if (redirect.State != state || string.IsNullOrEmpty(redirect.Code))
                throw new GoogleCalendarException("授权回调校验失败（state 不匹配），请重试");

            var form = new Dictionary<string, string>
            {
                ["code"] = redirect.Code,
                ["client_id"] = _credentials.ClientId,
                ["redirect_uri"] = receiver.RedirectUri,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = verifier
            };
            if (HasClientSecret)
                form["client_secret"] = _credentials.ClientSecret;

            var token = await PostTokenAsync(form, cts.Token).ConfigureAwait(false);
            if (!token.IsSuccess)
                throw new GoogleCalendarException(DescribeTokenError(token));
            if (string.IsNullOrEmpty(token.RefreshToken))
                throw new GoogleCalendarException("Google 没有返回刷新令牌，请到 Google 账户的“第三方访问”里移除 DeskCorral 后重试");

            _accessToken = token.AccessToken;
            _accessTokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, token.ExpiresInSeconds - 60));
            _credentials.RefreshToken = token.RefreshToken;
            _credentials.AccountEmail = GoogleOAuth.TryReadEmailFromIdToken(token.IdToken);
            PersistCredentials();

            State = GoogleCalendarState.Connected;
            LastError = null;
            RaiseChanged();
        }
        catch (OperationCanceledException)
        {
            State = ComputeIdleState();
            LastError = cts.IsCancellationRequested && ReferenceEquals(_connectCts, cts) ? "等待浏览器授权超时或已取消" : null;
            RaiseChanged();
            return false;
        }
        catch (Exception ex) when (ex is GoogleCalendarException or HttpRequestException or SocketException or IOException or Win32Exception)
        {
            State = ComputeIdleState();
            LastError = ex is GoogleCalendarException ? ex.Message : $"连接失败：{ex.Message}";
            RaiseChanged();
            return false;
        }
        finally
        {
            if (ReferenceEquals(_connectCts, cts))
                _connectCts = null;
            cts.Dispose();
        }

        await SyncAsync(calendarIds).ConfigureAwait(false);
        return true;
    }

    public void CancelConnect() => _connectCts?.Cancel();

    /// <summary>断开：尽力向 Google 撤销授权，并删除本机的刷新令牌与内存缓存。</summary>
    public async Task DisconnectAsync()
    {
        string? refresh = _credentials.RefreshToken;
        _credentials.RefreshToken = null;
        _credentials.AccountEmail = null;
        PersistCredentials();
        ClearSession();
        State = ComputeIdleState();
        LastError = null;
        RaiseChanged();

        if (string.IsNullOrEmpty(refresh)) return;
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refresh });
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var _ = await GetOrCreateHttpClient().PostAsync(GoogleOAuth.RevokeEndpoint, content, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // 撤销失败不影响本机断开；用户也可以在 Google 账户安全页手动移除
        }
    }

    /// <summary>
    /// 拉取日历列表与今天起 15 天的日程。calendarIds 为 null 时跟随 Google 网页里勾选显示的日历。
    /// 正在同步时直接返回（不排队）。
    /// </summary>
    public async Task SyncAsync(IReadOnlyCollection<string>? calendarIds, CancellationToken cancellationToken = default)
    {
        if (_disposed || State != GoogleCalendarState.Connected)
            return;
        if (!await _syncGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;

        IsSyncing = true;
        RaiseChanged();
        try
        {
            var calendars = new List<GoogleCalendarInfo>();
            string? pageToken = null;
            for (int page = 0; page < MaxPages; page++)
            {
                string json = await SendAsync(HttpMethod.Get, GoogleCalendarApi.BuildCalendarListUrl(pageToken), null, cancellationToken).ConfigureAwait(false);
                var (items, next) = GoogleCalendarApi.ParseCalendarList(json);
                calendars.AddRange(items);
                pageToken = next;
                if (string.IsNullOrEmpty(pageToken)) break;
            }

            var chosen = SelectCalendars(calendars, calendarIds).Take(MaxCalendars).ToList();
            DateTime today = DateTime.Today;
            var timeMin = new DateTimeOffset(today, TimeZoneInfo.Local.GetUtcOffset(today));
            DateTime endDay = today.AddDays(AgendaLayout.MaxDaysAhead + 1);
            var timeMax = new DateTimeOffset(endDay, TimeZoneInfo.Local.GetUtcOffset(endDay));

            var events = new List<AgendaEvent>();
            var seen = new HashSet<(string, string)>();
            foreach (var cal in chosen)
            {
                pageToken = null;
                for (int page = 0; page < MaxPages; page++)
                {
                    string json = await SendAsync(HttpMethod.Get,
                        GoogleCalendarApi.BuildEventsUrl(cal.Id, timeMin, timeMax, pageToken), null, cancellationToken).ConfigureAwait(false);
                    var (items, next) = GoogleCalendarApi.ParseEvents(json, cal.Id, cal.ColorHex);
                    foreach (var ev in items)
                    {
                        if (seen.Add((ev.CalendarId, ev.Id)))
                            events.Add(ev);
                    }
                    pageToken = next;
                    if (string.IsNullOrEmpty(pageToken)) break;
                }
            }

            _calendars = calendars;
            _events = events;
            LastSyncLocal = DateTime.Now;
            LastError = null;
        }
        catch (GoogleCalendarException ex)
        {
            LastError = ex.Message;
            LastErrorActionUrl = ex.ActionUrl;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            LastError = cancellationToken.IsCancellationRequested ? null : "网络不可用，稍后自动重试";
        }
        finally
        {
            IsSyncing = false;
            _syncGate.Release();
            RaiseChanged();
        }
    }

    public static IEnumerable<GoogleCalendarInfo> SelectCalendars(IReadOnlyList<GoogleCalendarInfo> calendars, IReadOnlyCollection<string>? calendarIds)
    {
        if (calendarIds != null)
        {
            var set = new HashSet<string>(calendarIds, StringComparer.Ordinal);
            return calendars.Where(c => set.Contains(c.Id));
        }
        return calendars.Where(c => c.IsSelectedInGoogle || c.IsPrimary);
    }

    /// <summary>新建一条日程并立即并入内存缓存。失败抛出 <see cref="GoogleCalendarException"/>。</summary>
    public async Task<AgendaEvent> CreateEventAsync(string? calendarId, AgendaQuickAddResult draft, CancellationToken cancellationToken = default)
    {
        if (State != GoogleCalendarState.Connected)
            throw new GoogleCalendarException("尚未连接 Google 日历");

        string target = string.IsNullOrWhiteSpace(calendarId) ? "primary" : calendarId;
        string? iana = TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out string? id) ? id : null;
        string body = GoogleCalendarApi.BuildInsertEventBody(draft, iana);

        try
        {
            string json = await SendAsync(HttpMethod.Post, GoogleCalendarApi.BuildInsertEventUrl(target), body, cancellationToken).ConfigureAwait(false);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            string resolvedCalendar = target == "primary"
                ? _calendars.FirstOrDefault(c => c.IsPrimary)?.Id ?? target
                : target;
            string color = _calendars.FirstOrDefault(c => c.Id == resolvedCalendar)?.ColorHex ?? GoogleCalendarApi.DefaultColorHex;
            var created = GoogleCalendarApi.TryParseEvent(doc.RootElement, resolvedCalendar, color)
                ?? throw new GoogleCalendarException("日程已创建，但返回内容无法解析");

            _events = [.. _events, created];
            RaiseChanged();
            return created;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new GoogleCalendarException("网络不可用，日程未创建");
        }
    }

    private async Task<string> SendAsync(HttpMethod method, string url, string? jsonBody, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string token = await GetAccessTokenAsync(forceRefresh: attempt > 0, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (jsonBody != null)
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

            using var response = await GetOrCreateHttpClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return body;

            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                continue;

            if (response.StatusCode == HttpStatusCode.Forbidden &&
                GoogleCalendarApi.TryReadApiDisabledEnableUrl(body) is { } enableUrl)
            {
                throw new GoogleCalendarException(
                    "你的 Google Cloud 项目还没启用 Google Calendar API。启用后等 1–2 分钟再重试。", enableUrl);
            }

            string? message = GoogleCalendarApi.TryReadErrorMessage(body);
            throw new GoogleCalendarException(response.StatusCode switch
            {
                HttpStatusCode.Forbidden => $"没有权限：{message ?? "请确认已在 Google Cloud 项目中启用 Google Calendar API"}",
                HttpStatusCode.NotFound => "找不到这本日历（可能已被删除或取消共享）",
                (HttpStatusCode)429 => "请求过于频繁，稍后自动重试",
                _ => $"Google 日历返回错误 {(int)response.StatusCode}{(message != null ? "：" + message : string.Empty)}"
            });
        }
        throw new GoogleCalendarException("授权已失效，请重新连接 Google 日历");
    }

    private async Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && !string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _accessTokenExpiresUtc)
                return _accessToken;

            if (!_credentials.HasRefreshToken)
                throw MarkNeedsReconnect();

            var form = new Dictionary<string, string>
            {
                ["client_id"] = _credentials.ClientId,
                ["refresh_token"] = _credentials.RefreshToken!,
                ["grant_type"] = "refresh_token"
            };
            if (HasClientSecret)
                form["client_secret"] = _credentials.ClientSecret;

            var token = await PostTokenAsync(form, cancellationToken).ConfigureAwait(false);
            if (token.Error is "invalid_grant" or "unauthorized_client" or "invalid_client")
            {
                _credentials.RefreshToken = null;
                PersistCredentials();
                throw MarkNeedsReconnect();
            }
            if (!token.IsSuccess)
                throw new GoogleCalendarException(DescribeTokenError(token));

            _accessToken = token.AccessToken;
            _accessTokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, token.ExpiresInSeconds - 60));
            if (!string.IsNullOrEmpty(token.RefreshToken))
            {
                _credentials.RefreshToken = token.RefreshToken;
                PersistCredentials();
            }
            return _accessToken!;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private GoogleCalendarException MarkNeedsReconnect()
    {
        ClearSession();
        State = GoogleCalendarState.NeedsReconnect;
        return new GoogleCalendarException("授权已失效，请在设置中重新连接 Google 日历");
    }

    private async Task<OAuthTokenResponse> PostTokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await GetOrCreateHttpClient().PostAsync(GoogleOAuth.TokenEndpoint, content, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return GoogleOAuth.ParseTokenResponse(body);
    }

    private static string DescribeTokenError(OAuthTokenResponse token) => token.Error switch
    {
        "invalid_client" => "OAuth 客户端 ID 或密钥不正确",
        "invalid_grant" => "授权码已失效，请重试",
        "unauthorized_client" => "此 OAuth 客户端不允许桌面应用授权，请创建“桌面应用”类型的客户端",
        _ => $"获取令牌失败：{token.ErrorDescription ?? token.Error ?? "未知错误"}"
    };

    private void ClearSession()
    {
        _accessToken = null;
        _accessTokenExpiresUtc = default;
        _events = [];
        _calendars = [];
        LastSyncLocal = null;
    }

    private void PersistCredentials()
    {
        try
        {
            if (!_credentials.HasClient && !_credentials.HasRefreshToken)
                _store.Delete();
            else
                _store.Save(_credentials);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            LastError = "无法保存 Google 日历凭据";
        }
    }

    private static void OpenInBrowser(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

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
                ConnectTimeout = TimeSpan.FromSeconds(8),
                MaxConnectionsPerServer = 2,
                AutomaticDecompression = DecompressionMethods.All
            };
            _httpClient = new HttpClient(handler, disposeHandler: _customHandler == null) { Timeout = NetworkTimeout };
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DeskCorral (gzip)");
            return _httpClient;
        }
    }

    private void RaiseChanged()
    {
        if (_disposed) return;
        var handler = Changed;
        if (handler == null) return;
        if (_syncContext != null && SynchronizationContext.Current != _syncContext)
            _syncContext.Post(_ => { if (!_disposed) Changed?.Invoke(); }, null);
        else
            handler();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connectCts?.Cancel();
        lock (_httpLock)
        {
            _httpClient?.Dispose();
            _httpClient = null;
        }
    }
}
