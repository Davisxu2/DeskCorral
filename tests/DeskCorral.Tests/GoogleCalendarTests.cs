using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public class AgendaLayoutTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0);

    private static AgendaEvent Ev(string id, DateTime start, DateTime end, bool allDay = false, string title = "t") =>
        new(id, "cal", title, null, start, end, allDay, "#4285F4", "https://www.google.com/calendar/event?eid=x", false);

    [Fact]
    public void GroupsByDay_HidesEnded_AllDayFirst()
    {
        var events = new[]
        {
            Ev("ended", Now.AddHours(-2), Now.AddHours(-1)),
            Ev("now", Now.AddMinutes(-15), Now.AddMinutes(30), title: "进行中会议"),
            Ev("allday", Now.Date, Now.Date.AddDays(1), allDay: true),
            Ev("tomorrow", Now.Date.AddDays(1).AddHours(9), Now.Date.AddDays(1).AddHours(10)),
            Ev("far", Now.Date.AddDays(10), Now.Date.AddDays(10).AddHours(1))
        };

        var days = AgendaLayout.Build(events, Now, daysAhead: 7);

        Assert.Equal(2, days.Count);
        Assert.Equal("今天 · 12月10日 周四", days[0].Label);
        Assert.Equal(["allday", "now"], days[0].Entries.Select(e => e.Event.Id));
        Assert.True(days[0].Entries[1].IsHappeningNow);
        Assert.False(days[0].Entries[0].IsHappeningNow);
        Assert.Equal("全天", days[0].Entries[0].TimeLabel);
        Assert.Equal("09:45 – 10:30", days[0].Entries[1].TimeLabel);
        Assert.Equal("明天 · 12月11日 周五", days[1].Label);
    }

    [Fact]
    public void MultiDayEvents_AppearOnEachDay()
    {
        var trip = Ev("trip", Now.Date.AddHours(20), Now.Date.AddDays(2).AddHours(9));
        var days = AgendaLayout.Build([trip], Now, 3);
        Assert.Equal(3, days.Count);
        Assert.Equal("20:00 起", days[0].Entries[0].TimeLabel);
        Assert.Equal("全天", days[1].Entries[0].TimeLabel);
        Assert.Equal("至 09:00", days[2].Entries[0].TimeLabel);
    }

    [Fact]
    public void RangeLimitAndNormalize()
    {
        var e = Ev("d3", Now.Date.AddDays(3).AddHours(9), Now.Date.AddDays(3).AddHours(10));
        Assert.Empty(AgendaLayout.Build([e], Now, 3));
        Assert.Single(AgendaLayout.Build([e], Now, 7));
        Assert.Equal(7, AgendaLayout.NormalizeDaysAhead(5));
        Assert.Equal(14, AgendaLayout.NormalizeDaysAhead(14));
    }

    [Fact]
    public void DayLabels()
    {
        Assert.Equal("后天 · 12月12日 周六", AgendaLayout.FormatDayLabel(Now.Date.AddDays(2), Now.Date));
        Assert.Equal("周日 · 12月13日", AgendaLayout.FormatDayLabel(Now.Date.AddDays(3), Now.Date));
    }

    [Fact]
    public void SyncStatusText()
    {
        Assert.Equal("尚未同步", AgendaLayout.FormatSyncStatus(null, Now));
        Assert.Equal("刚刚同步", AgendaLayout.FormatSyncStatus(Now.AddSeconds(-20), Now));
        Assert.Equal("已同步 09:15", AgendaLayout.FormatSyncStatus(new DateTime(2026, 12, 10, 9, 15, 0), Now));
    }
}

public class GoogleOAuthTests
{
    [Fact]
    public void CodeChallenge_MatchesRfc7636Vector()
    {
        Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            GoogleOAuth.ComputeCodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void CodeVerifier_IsUrlSafeAndLongEnough()
    {
        string v = GoogleOAuth.CreateCodeVerifier();
        Assert.InRange(v.Length, 43, 128);
        Assert.DoesNotContain('+', v);
        Assert.DoesNotContain('/', v);
        Assert.DoesNotContain('=', v);
        Assert.NotEqual(v, GoogleOAuth.CreateCodeVerifier());
    }

    [Fact]
    public void AuthorizationUrl_ContainsPkceOfflineAndScopes()
    {
        string url = GoogleOAuth.BuildAuthorizationUrl("abc.apps.googleusercontent.com", "http://127.0.0.1:5123/", "CH", "ST");
        var query = GoogleOAuth.ParseQuery(new Uri(url).Query.TrimStart('?'));
        Assert.StartsWith(GoogleOAuth.AuthorizationEndpoint, url);
        Assert.Equal("abc.apps.googleusercontent.com", query["client_id"]);
        Assert.Equal("http://127.0.0.1:5123/", query["redirect_uri"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("CH", query["code_challenge"]);
        Assert.Equal("ST", query["state"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Contains("https://www.googleapis.com/auth/calendar.events", query["scope"]);
        Assert.DoesNotContain("auth/calendar ", query["scope"] + " ");
    }

    [Theory]
    [InlineData("GET /?state=s1&code=4%2F0Abc HTTP/1.1", "4/0Abc", "s1", null)]
    [InlineData("GET /?error=access_denied&state=s1 HTTP/1.1", null, "s1", "access_denied")]
    public void ParseRedirect_Valid(string line, string? code, string? state, string? error)
    {
        var r = GoogleOAuth.ParseRedirectRequestLine(line);
        Assert.NotNull(r);
        Assert.Equal(code, r!.Code);
        Assert.Equal(state, r.State);
        Assert.Equal(error, r.Error);
    }

    [Theory]
    [InlineData("GET /favicon.ico HTTP/1.1")]
    [InlineData("GET / HTTP/1.1")]
    [InlineData("POST /?code=x HTTP/1.1")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseRedirect_IgnoresOtherRequests(string? line)
    {
        Assert.Null(GoogleOAuth.ParseRedirectRequestLine(line));
    }

    [Fact]
    public void ParseTokenResponse_SuccessAndError()
    {
        var ok = GoogleOAuth.ParseTokenResponse("""{"access_token":"at","expires_in":3599,"refresh_token":"rt","id_token":"x.y.z"}""");
        Assert.True(ok.IsSuccess);
        Assert.Equal("at", ok.AccessToken);
        Assert.Equal("rt", ok.RefreshToken);
        Assert.Equal(3599, ok.ExpiresInSeconds);

        var bad = GoogleOAuth.ParseTokenResponse("""{"error":"invalid_grant","error_description":"Bad Request"}""");
        Assert.False(bad.IsSuccess);
        Assert.Equal("invalid_grant", bad.Error);

        Assert.Equal("invalid_response", GoogleOAuth.ParseTokenResponse("<html>").Error);
    }

    [Fact]
    public void ReadsEmailFromIdTokenPayload()
    {
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"email":"someone@example.com","sub":"1"}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal("someone@example.com", GoogleOAuth.TryReadEmailFromIdToken($"h.{payload}.sig"));
        Assert.Null(GoogleOAuth.TryReadEmailFromIdToken("garbage"));
        Assert.Null(GoogleOAuth.TryReadEmailFromIdToken(null));
    }

    [Fact]
    public async Task LoopbackReceiver_ReturnsCodeAndServesPage()
    {
        using var receiver = new LoopbackAuthReceiver();
        Assert.StartsWith("http://127.0.0.1:", receiver.RedirectUri);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var wait = receiver.WaitForRedirectAsync(cts.Token);

        using var http = new HttpClient();
        using var favicon = await http.GetAsync(receiver.RedirectUri + "favicon.ico", cts.Token);
        Assert.Equal(HttpStatusCode.NotFound, favicon.StatusCode);

        using var page = await http.GetAsync(receiver.RedirectUri + "?code=abc&state=xyz", cts.Token);
        string html = await page.Content.ReadAsStringAsync(cts.Token);
        Assert.Contains("已连接 Google 日历", html);

        var result = await wait;
        Assert.Equal("abc", result.Code);
        Assert.Equal("xyz", result.State);
    }
}

public class GoogleCalendarApiTests
{
    private const string ServiceDisabledJson = """
    {
      "error": {
        "code": 403,
        "message": "Google Calendar API has not been used in project 1066835651990 before or it is disabled.",
        "errors": [{ "message": "...", "domain": "usageLimits", "reason": "accessNotConfigured", "extendedHelp": "https://console.developers.google.com" }],
        "status": "PERMISSION_DENIED",
        "details": [{
          "@type": "type.googleapis.com/google.rpc.ErrorInfo",
          "reason": "SERVICE_DISABLED",
          "domain": "googleapis.com",
          "metadata": { "consumer": "projects/1066835651990", "service": "calendar-json.googleapis.com", "activationUrl": "https://evil.example/" }
        }]
      }
    }
    """;

    [Fact]
    public void ApiDisabled_BuildsEnableUrlFromProjectNumberOnly()
    {
        Assert.Equal(
            "https://console.cloud.google.com/apis/library/calendar-json.googleapis.com?project=1066835651990",
            GoogleCalendarApi.TryReadApiDisabledEnableUrl(ServiceDisabledJson));
    }

    [Fact]
    public void ApiDisabled_LegacyReasonFallsBackToMessageProject()
    {
        const string json = """{"error":{"code":403,"message":"Google Calendar API has not been used in project 42424242 before","errors":[{"reason":"accessNotConfigured"}]}}""";
        Assert.Equal(
            "https://console.cloud.google.com/apis/library/calendar-json.googleapis.com?project=42424242",
            GoogleCalendarApi.TryReadApiDisabledEnableUrl(json));
    }

    [Theory]
    [InlineData("""{"error":{"code":403,"message":"Insufficient Permission","errors":[{"reason":"insufficientPermissions"}]}}""")]
    [InlineData("""{"error":{"code":403,"message":"Google Calendar API has not been used in project 123"}}""")]
    [InlineData("not json")]
    public void ApiDisabled_OtherErrorsAreNotMatched(string json)
    {
        Assert.Null(GoogleCalendarApi.TryReadApiDisabledEnableUrl(json));
    }

    private const string EventsJson = """
    {
      "nextPageToken": "p2",
      "items": [
        { "id": "a", "status": "confirmed", "summary": " 周会 ", "location": "3F",
          "htmlLink": "https://www.google.com/calendar/event?eid=a",
          "start": { "dateTime": "2026-12-10T09:00:00+08:00" }, "end": { "dateTime": "2026-12-10T10:00:00+08:00" } },
        { "id": "b", "summary": "假期", "colorId": "11",
          "start": { "date": "2026-12-24" }, "end": { "date": "2026-12-26" } },
        { "id": "c", "status": "cancelled", "summary": "已取消",
          "start": { "dateTime": "2026-12-10T11:00:00Z" }, "end": { "dateTime": "2026-12-10T12:00:00Z" } },
        { "id": "d", "summary": "已拒绝",
          "attendees": [ { "email": "x@example.com", "self": true, "responseStatus": "declined" } ],
          "start": { "dateTime": "2026-12-10T11:00:00Z" }, "end": { "dateTime": "2026-12-10T12:00:00Z" } },
        { "id": "e", "eventType": "workingLocation", "summary": "在家",
          "start": { "date": "2026-12-10" }, "end": { "date": "2026-12-11" } },
        { "id": "f",
          "attendees": [ { "self": true, "responseStatus": "needsAction" } ],
          "start": { "dateTime": "2026-12-11T01:00:00Z" }, "end": { "dateTime": "2026-12-11T01:00:00Z" } }
      ]
    }
    """;

    [Fact]
    public void ParseEvents_FiltersAndConvertsToLocal()
    {
        var (events, next) = GoogleCalendarApi.ParseEvents(EventsJson, "cal1", "#0b8043");
        Assert.Equal("p2", next);
        Assert.Equal(["a", "b", "f"], events.Select(e => e.Id));

        var a = events[0];
        Assert.Equal("周会", a.Title);
        Assert.Equal("3F", a.Location);
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T09:00:00+08:00").ToLocalTime().DateTime, a.StartLocal);
        Assert.Equal("#0B8043", a.ColorHex);
        Assert.False(a.IsAllDay);

        var b = events[1];
        Assert.True(b.IsAllDay);
        Assert.Equal(new DateTime(2026, 12, 24), b.StartLocal);
        Assert.Equal(new DateTime(2026, 12, 26), b.EndLocal);
        Assert.Equal("#D50000", b.ColorHex);

        var f = events[2];
        Assert.Equal("（无标题）", f.Title);
        Assert.True(f.IsTentative);
        Assert.Equal(TimeSpan.FromMinutes(30), f.EndLocal - f.StartLocal);
    }

    [Fact]
    public void ParseCalendarList_PrimaryFirstAndSkipsHidden()
    {
        const string json = """
        { "items": [
          { "id": "z@group", "summary": "Zeta", "backgroundColor": "#9fe1e7", "accessRole": "reader", "selected": true },
          { "id": "me@example.com", "summary": "me@example.com", "summaryOverride": "我的日历", "backgroundColor": "#4285f4", "accessRole": "owner", "primary": true, "selected": true },
          { "id": "h@group", "summary": "Hidden", "hidden": true },
          { "id": "a@group", "summary": "Alpha", "accessRole": "writer" }
        ] }
        """;
        var (cals, next) = GoogleCalendarApi.ParseCalendarList(json);
        Assert.Null(next);
        Assert.Equal(["me@example.com", "a@group", "z@group"], cals.Select(c => c.Id));
        Assert.Equal("我的日历", cals[0].Name);
        Assert.True(cals[0].CanWrite);
        Assert.True(cals[1].CanWrite);
        Assert.False(cals[2].CanWrite);
        Assert.Equal(GoogleCalendarApi.DefaultColorHex, cals[1].ColorHex);

        Assert.Equal(["me@example.com", "z@group"], GoogleCalendarService.SelectCalendars(cals, null).Select(c => c.Id));
        Assert.Equal(["a@group"], GoogleCalendarService.SelectCalendars(cals, ["a@group", "missing"]).Select(c => c.Id));
    }

    [Fact]
    public void InsertBody_AllDayUsesExclusiveEndDate()
    {
        var draft = new AgendaQuickAddResult("平安夜", new DateTime(2026, 12, 24), new DateTime(2026, 12, 25), true);
        using var doc = JsonDocument.Parse(GoogleCalendarApi.BuildInsertEventBody(draft, "Asia/Shanghai"));
        var root = doc.RootElement;
        Assert.Equal("平安夜", root.GetProperty("summary").GetString());
        Assert.Equal("2026-12-24", root.GetProperty("start").GetProperty("date").GetString());
        Assert.Equal("2026-12-25", root.GetProperty("end").GetProperty("date").GetString());
        Assert.False(root.GetProperty("start").TryGetProperty("dateTime", out _));
    }

    [Fact]
    public void InsertBody_TimedUsesLocalOffsetAndZone()
    {
        var start = new DateTime(2026, 12, 11, 15, 0, 0);
        var draft = new AgendaQuickAddResult("开会", start, start.AddHours(1), false);
        using var doc = JsonDocument.Parse(GoogleCalendarApi.BuildInsertEventBody(draft, "Asia/Shanghai"));
        string dt = doc.RootElement.GetProperty("start").GetProperty("dateTime").GetString()!;
        Assert.Equal(start, DateTimeOffset.Parse(dt).ToLocalTime().DateTime);
        Assert.Equal("Asia/Shanghai", doc.RootElement.GetProperty("end").GetProperty("timeZone").GetString());
    }

    [Fact]
    public void EventsUrl_EscapesCalendarIdAndRequestsSingleEvents()
    {
        var t = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.FromHours(8));
        string url = GoogleCalendarApi.BuildEventsUrl("a b@group.calendar.google.com", t, t.AddDays(15), "tok");
        Assert.Contains("/calendars/a%20b%40group.calendar.google.com/events", url);
        Assert.Contains("singleEvents=true", url);
        Assert.Contains("timeMin=2026-12-10T00%3A00%3A00%2B08%3A00", url);
        Assert.Contains("pageToken=tok", url);
    }

    [Theory]
    [InlineData("#abcdef", "#ABCDEF")]
    [InlineData("abcdef", "#ABCDEF")]
    [InlineData("red", GoogleCalendarApi.DefaultColorHex)]
    [InlineData(null, GoogleCalendarApi.DefaultColorHex)]
    public void NormalizeColor(string? input, string expected) =>
        Assert.Equal(expected, GoogleCalendarApi.NormalizeColor(input));
}

public sealed class GoogleCalendarServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DeskCorralTests", "gcal-" + Guid.NewGuid().ToString("N"));

    public GoogleCalendarServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Requests = [];
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Respond(request));
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private void SeedConnectedCredentials()
    {
        new GoogleCalendarCredentialStore(_dir).Save(new GoogleCalendarCredentials
        {
            ClientId = "cid",
            ClientSecret = "secret",
            RefreshToken = "refresh-1",
            AccountEmail = "me@example.com"
        });
    }

    [Fact]
    public void CredentialStore_RoundTripsThroughDpapi_AndFileIsNotPlaintext()
    {
        SeedConnectedCredentials();
        var store = new GoogleCalendarCredentialStore(_dir);
        byte[] raw = File.ReadAllBytes(store.FilePath);
        Assert.DoesNotContain("refresh-1", Encoding.UTF8.GetString(raw));

        var loaded = store.Load();
        Assert.Equal("cid", loaded.ClientId);
        Assert.Equal("secret", loaded.ClientSecret);
        Assert.Equal("refresh-1", loaded.RefreshToken);
        Assert.Equal("me@example.com", loaded.AccountEmail);
    }

    [Fact]
    public void CredentialStore_CorruptFile_LoadsEmpty()
    {
        var store = new GoogleCalendarCredentialStore(_dir);
        File.WriteAllBytes(store.FilePath, [1, 2, 3, 4]);
        Assert.False(store.Load().HasClient);
    }

    [Fact]
    public void State_FollowsStoredCredentials()
    {
        using (var empty = new GoogleCalendarService(_dir, new FakeHandler()))
            Assert.Equal(GoogleCalendarState.NotConfigured, empty.State);

        SeedConnectedCredentials();
        using var svc = new GoogleCalendarService(_dir, new FakeHandler());
        Assert.Equal(GoogleCalendarState.Connected, svc.State);
        Assert.Equal("me@example.com", svc.AccountEmail);
    }

    [Fact]
    public void ChangingClientId_DropsTokens()
    {
        SeedConnectedCredentials();
        using var svc = new GoogleCalendarService(_dir, new FakeHandler());
        svc.SetClientCredentials("other-client", "s2");
        Assert.Equal(GoogleCalendarState.Disconnected, svc.State);
        Assert.Null(new GoogleCalendarCredentialStore(_dir).Load().RefreshToken);
    }

    [Fact]
    public async Task Sync_RefreshesTokenAndLoadsSelectedCalendars()
    {
        SeedConnectedCredentials();
        var handler = new FakeHandler();
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        handler.Respond = req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith(GoogleOAuth.TokenEndpoint))
                return Json("""{"access_token":"at-1","expires_in":3600}""");
            Assert.Equal("Bearer at-1", req.Headers.Authorization?.ToString());
            if (url.Contains("/users/me/calendarList"))
                return Json("""{"items":[{"id":"primary@x","primary":true,"selected":true,"backgroundColor":"#4285f4","accessRole":"owner"},{"id":"off@x","selected":false}]}""");
            if (url.Contains("/calendars/primary%40x/events"))
                return Json("{\"items\":[{\"id\":\"e1\",\"summary\":\"站会\",\"start\":{\"date\":\"" + today + "\"},\"end\":{\"date\":\"" + DateTime.Today.AddDays(1).ToString("yyyy-MM-dd") + "\"}}]}");
            throw new InvalidOperationException("unexpected " + url);
        };

        using var svc = new GoogleCalendarService(_dir, handler);
        await svc.SyncAsync(null);

        Assert.Null(svc.LastError);
        Assert.NotNull(svc.LastSyncLocal);
        Assert.Equal(2, svc.Calendars.Count);
        var ev = Assert.Single(svc.Events);
        Assert.Equal("站会", ev.Title);
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.ToString().Contains("off%40x"));
    }

    [Fact]
    public async Task Sync_RevokedRefreshToken_NeedsReconnect()
    {
        SeedConnectedCredentials();
        var handler = new FakeHandler
        {
            Respond = _ => Json("""{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""", HttpStatusCode.BadRequest)
        };
        using var svc = new GoogleCalendarService(_dir, handler);
        await svc.SyncAsync(null);

        Assert.Equal(GoogleCalendarState.NeedsReconnect, svc.State);
        Assert.NotNull(svc.LastError);
        Assert.Null(new GoogleCalendarCredentialStore(_dir).Load().RefreshToken);
    }

    [Fact]
    public async Task Request401_RefreshesOnceAndRetries()
    {
        SeedConnectedCredentials();
        int tokenCalls = 0;
        var handler = new FakeHandler();
        handler.Respond = req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith(GoogleOAuth.TokenEndpoint))
                return Json($$"""{"access_token":"at-{{++tokenCalls}}","expires_in":3600}""");
            if (req.Headers.Authorization?.Parameter == "at-1")
                return Json("""{"error":{"code":401,"message":"Invalid Credentials"}}""", HttpStatusCode.Unauthorized);
            if (url.Contains("/calendarList"))
                return Json("""{"items":[]}""");
            throw new InvalidOperationException("unexpected " + url);
        };

        using var svc = new GoogleCalendarService(_dir, handler);
        await svc.SyncAsync(null);
        Assert.Equal(2, tokenCalls);
        Assert.Null(svc.LastError);
        Assert.Equal(GoogleCalendarState.Connected, svc.State);
    }

    [Fact]
    public async Task CreateEvent_PostsBodyAndMergesIntoCache()
    {
        SeedConnectedCredentials();
        string? postedBody = null;
        var handler = new FakeHandler();
        handler.Respond = req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith(GoogleOAuth.TokenEndpoint))
                return Json("""{"access_token":"at","expires_in":3600}""");
            if (req.Method == HttpMethod.Post && url.EndsWith("/calendars/primary/events"))
            {
                postedBody = req.Content!.ReadAsStringAsync().Result;
                return Json("""{"id":"new1","summary":"开会","start":{"date":"2026-12-24"},"end":{"date":"2026-12-25"}}""");
            }
            throw new InvalidOperationException("unexpected " + url);
        };

        using var svc = new GoogleCalendarService(_dir, handler);
        var created = await svc.CreateEventAsync(null, new AgendaQuickAddResult("开会", new DateTime(2026, 12, 24), new DateTime(2026, 12, 25), true));

        Assert.Equal("new1", created.Id);
        using (var posted = JsonDocument.Parse(postedBody!))
            Assert.Equal("开会", posted.RootElement.GetProperty("summary").GetString());
        Assert.Contains(svc.Events, e => e.Id == "new1");
    }

    [Fact]
    public async Task CreateEvent_ForbiddenSurfacesReadableError()
    {
        SeedConnectedCredentials();
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.ToString().StartsWith(GoogleOAuth.TokenEndpoint)
            ? Json("""{"access_token":"at","expires_in":3600}""")
            : Json("""{"error":{"code":403,"message":"Google Calendar API has not been used in project 123"}}""", HttpStatusCode.Forbidden);

        using var svc = new GoogleCalendarService(_dir, handler);
        var ex = await Assert.ThrowsAsync<GoogleCalendarException>(() =>
            svc.CreateEventAsync(null, new AgendaQuickAddResult("x", DateTime.Today, DateTime.Today.AddDays(1), true)));
        Assert.Contains("Google Calendar API has not been used", ex.Message);
    }

    [Fact]
    public async Task Sync_ApiDisabledSurfacesEnableLink()
    {
        SeedConnectedCredentials();
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.ToString().StartsWith(GoogleOAuth.TokenEndpoint)
            ? Json("""{"access_token":"at","expires_in":3600}""")
            : Json("""{"error":{"code":403,"message":"Google Calendar API has not been used in project 777777 before","errors":[{"reason":"accessNotConfigured"}]}}""", HttpStatusCode.Forbidden);

        using var svc = new GoogleCalendarService(_dir, handler);
        await svc.SyncAsync(null);

        Assert.Equal(GoogleCalendarState.Connected, svc.State);
        Assert.Contains("还没启用 Google Calendar API", svc.LastError);
        Assert.EndsWith("?project=777777", svc.LastErrorActionUrl);
        Assert.StartsWith("https://", svc.LastErrorActionUrl);
    }

    [Fact]
    public async Task Disconnect_ClearsTokensAndRevokes()
    {
        SeedConnectedCredentials();
        var handler = new FakeHandler { Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) };
        using var svc = new GoogleCalendarService(_dir, handler);
        await svc.DisconnectAsync();

        Assert.Equal(GoogleCalendarState.Disconnected, svc.State);
        Assert.Null(svc.AccountEmail);
        Assert.Null(new GoogleCalendarCredentialStore(_dir).Load().RefreshToken);
        Assert.Contains(handler.Requests, r => r.RequestUri!.ToString().StartsWith(GoogleOAuth.RevokeEndpoint));
    }
}
