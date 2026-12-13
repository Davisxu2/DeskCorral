using System.IO;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DeskCorral.Services;

/// <summary>一条已展开（单次实例）的日程，时间均已换算为本机时区。</summary>
public sealed record AgendaEvent(
    string Id,
    string CalendarId,
    string Title,
    string? Location,
    DateTime StartLocal,
    DateTime EndLocal,
    bool IsAllDay,
    string ColorHex,
    string? HtmlLink,
    bool IsTentative);

/// <summary>用户 Google 账户里的一本日历。</summary>
public sealed record GoogleCalendarInfo(
    string Id,
    string Name,
    string ColorHex,
    bool IsPrimary,
    bool IsSelectedInGoogle,
    bool CanWrite);

/// <summary>
/// Google Calendar API v3 的请求拼装与 JSON 解析（纯逻辑，可单测，不碰网络）。
/// </summary>
public static partial class GoogleCalendarApi
{
    public const string BaseUrl = "https://www.googleapis.com/calendar/v3";
    public const string DefaultColorHex = "#4285F4";

    /// <summary>Google 日程自定义颜色 colorId 1–11 对应的色值（与网页版一致）。</summary>
    private static readonly Dictionary<string, string> EventColors = new(StringComparer.Ordinal)
    {
        ["1"] = "#7986CB", ["2"] = "#33B679", ["3"] = "#8E24AA", ["4"] = "#E67C73",
        ["5"] = "#F6BF26", ["6"] = "#F4511E", ["7"] = "#039BE5", ["8"] = "#616161",
        ["9"] = "#3F51B5", ["10"] = "#0B8043", ["11"] = "#D50000"
    };

    public static string BuildCalendarListUrl(string? pageToken) =>
        $"{BaseUrl}/users/me/calendarList?minAccessRole=reader&maxResults=250" +
        (string.IsNullOrEmpty(pageToken) ? string.Empty : "&pageToken=" + Uri.EscapeDataString(pageToken));

    public static string BuildEventsUrl(string calendarId, DateTimeOffset timeMin, DateTimeOffset timeMax, string? pageToken) =>
        $"{BaseUrl}/calendars/{Uri.EscapeDataString(calendarId)}/events" +
        $"?timeMin={Uri.EscapeDataString(FormatRfc3339(timeMin))}" +
        $"&timeMax={Uri.EscapeDataString(FormatRfc3339(timeMax))}" +
        "&singleEvents=true&orderBy=startTime&maxResults=250" +
        "&fields=" + Uri.EscapeDataString("nextPageToken,items(id,status,summary,location,htmlLink,colorId,start,end,attendees(self,responseStatus),eventType)") +
        (string.IsNullOrEmpty(pageToken) ? string.Empty : "&pageToken=" + Uri.EscapeDataString(pageToken));

    public static string BuildInsertEventUrl(string calendarId) =>
        $"{BaseUrl}/calendars/{Uri.EscapeDataString(calendarId)}/events";

    public static string FormatRfc3339(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>
    /// 生成 events.insert 请求体。全天日程用 date（结束日为不含当天的次日），定时日程用带本机偏移的 dateTime + IANA 时区。
    /// </summary>
    public static string BuildInsertEventBody(AgendaQuickAddResult draft, string? ianaTimeZone)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("summary", draft.Title);
            if (draft.IsAllDay)
            {
                DateTime endDate = draft.End.Date > draft.Start.Date ? draft.End.Date : draft.Start.Date.AddDays(1);
                w.WriteStartObject("start");
                w.WriteString("date", draft.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                w.WriteEndObject();
                w.WriteStartObject("end");
                w.WriteString("date", endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                w.WriteEndObject();
            }
            else
            {
                WriteDateTime(w, "start", draft.Start, ianaTimeZone);
                WriteDateTime(w, "end", draft.End, ianaTimeZone);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteDateTime(Utf8JsonWriter w, string name, DateTime local, string? ianaTimeZone)
    {
        var offset = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(local));
        w.WriteStartObject(name);
        w.WriteString("dateTime", FormatRfc3339(offset));
        if (!string.IsNullOrEmpty(ianaTimeZone))
            w.WriteString("timeZone", ianaTimeZone);
        w.WriteEndObject();
    }

    public static (List<GoogleCalendarInfo> Calendars, string? NextPageToken) ParseCalendarList(string json)
    {
        var list = new List<GoogleCalendarInfo>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                string? id = GetString(item, "id");
                if (string.IsNullOrEmpty(id)) continue;
                if (GetBool(item, "deleted") || GetBool(item, "hidden")) continue;

                string name = GetString(item, "summaryOverride") ?? GetString(item, "summary") ?? id;
                string role = GetString(item, "accessRole") ?? "reader";
                list.Add(new GoogleCalendarInfo(
                    id,
                    name,
                    NormalizeColor(GetString(item, "backgroundColor")),
                    GetBool(item, "primary"),
                    GetBool(item, "selected"),
                    role is "owner" or "writer"));
            }
        }

        // 主日历置顶，其余按名称排序，界面列表稳定
        list.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });
        return (list, GetString(root, "nextPageToken"));
    }

    /// <summary>
    /// 解析 events.list 结果：跳过已取消、自己已拒绝的日程，以及“工作地点 / 专注时间”这类非会议条目。
    /// </summary>
    public static (List<AgendaEvent> Events, string? NextPageToken) ParseEvents(string json, string calendarId, string calendarColorHex)
    {
        var list = new List<AgendaEvent>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var ev = TryParseEvent(item, calendarId, calendarColorHex);
                if (ev != null) list.Add(ev);
            }
        }
        return (list, GetString(root, "nextPageToken"));
    }

    public static AgendaEvent? TryParseEvent(JsonElement item, string calendarId, string calendarColorHex)
    {
        string? id = GetString(item, "id");
        if (string.IsNullOrEmpty(id)) return null;

        string status = GetString(item, "status") ?? "confirmed";
        if (status == "cancelled") return null;

        string eventType = GetString(item, "eventType") ?? "default";
        if (eventType is "workingLocation" or "focusTime" or "outOfOffice") return null;

        bool tentative = status == "tentative";
        if (item.TryGetProperty("attendees", out var attendees) && attendees.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in attendees.EnumerateArray())
            {
                if (!GetBool(a, "self")) continue;
                string response = GetString(a, "responseStatus") ?? string.Empty;
                if (response == "declined") return null;
                if (response is "tentative" or "needsAction") tentative = true;
            }
        }

        if (!TryParseEventTime(item, "start", out DateTime start, out bool startAllDay) ||
            !TryParseEventTime(item, "end", out DateTime end, out _))
        {
            return null;
        }
        if (end <= start)
            end = startAllDay ? start.AddDays(1) : start.AddMinutes(30);

        string title = GetString(item, "summary") is { Length: > 0 } s ? s.Trim() : "（无标题）";
        string? location = GetString(item, "location") is { Length: > 0 } loc ? loc.Trim() : null;
        string color = GetString(item, "colorId") is { } colorId && EventColors.TryGetValue(colorId, out string? ec)
            ? ec
            : NormalizeColor(calendarColorHex);

        return new AgendaEvent(id, calendarId, title, location, start, end, startAllDay, color, GetString(item, "htmlLink"), tentative);
    }

    private static bool TryParseEventTime(JsonElement item, string name, out DateTime local, out bool isAllDay)
    {
        local = default;
        isAllDay = false;
        if (!item.TryGetProperty(name, out var node) || node.ValueKind != JsonValueKind.Object)
            return false;

        if (GetString(node, "dateTime") is { } dt &&
            DateTimeOffset.TryParse(dt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
        {
            local = dto.ToLocalTime().DateTime;
            return true;
        }

        if (GetString(node, "date") is { } d &&
            DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            local = date;
            isAllDay = true;
            return true;
        }
        return false;
    }

    /// <summary>从 Google API 错误响应中取出可读的 message。</summary>
    public static string? TryReadErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object)
                    return GetString(err, "message");
                if (err.ValueKind == JsonValueKind.String)
                    return GetString(doc.RootElement, "error_description") ?? err.GetString();
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    /// <summary>
    /// 识别“Cloud 项目未启用 Google Calendar API”（reason = accessNotConfigured / SERVICE_DISABLED）。
    /// 命中时返回启用页地址：只用响应里的纯数字项目编号自行拼接，不直接打开 Google 返回的链接。
    /// </summary>
    public static string? TryReadApiDisabledEnableUrl(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("error", out var err) || err.ValueKind != JsonValueKind.Object)
                return null;

            bool disabled = false;
            string? project = null;
            if (err.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in errors.EnumerateArray())
                    disabled |= GetString(e, "reason") == "accessNotConfigured";
            }
            if (err.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in details.EnumerateArray())
                {
                    if (GetString(d, "reason") != "SERVICE_DISABLED") continue;
                    disabled = true;
                    if (d.TryGetProperty("metadata", out var meta))
                        project ??= ExtractProjectNumber(GetString(meta, "consumer"));
                }
            }
            if (!disabled) return null;

            project ??= ExtractProjectNumber(GetString(err, "message"));
            return project == null ? CalendarApiLibraryUrl : $"{CalendarApiLibraryUrl}?project={project}";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private const string CalendarApiLibraryUrl = "https://console.cloud.google.com/apis/library/calendar-json.googleapis.com";

    private static string? ExtractProjectNumber(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = ProjectNumberRegex().Match(text);
        return m.Success ? m.Groups[1].Value : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"project(?:s/|=| )(\d{4,20})\b")]
    private static partial System.Text.RegularExpressions.Regex ProjectNumberRegex();

    public static string NormalizeColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return DefaultColorHex;
        string h = hex.Trim();
        if (!h.StartsWith('#')) h = "#" + h;
        return h.Length == 7 && h.Skip(1).All(Uri.IsHexDigit) ? h.ToUpperInvariant() : DefaultColorHex;
    }

    private static string? GetString(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static bool GetBool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
