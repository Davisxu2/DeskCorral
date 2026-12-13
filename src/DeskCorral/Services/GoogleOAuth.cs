using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeskCorral.Services;

/// <summary>
/// Google OAuth 2.0 桌面应用授权（RFC 8252 本机回环重定向 + RFC 7636 PKCE）的纯逻辑部分：
/// 生成 code_verifier / challenge、拼授权地址、解析回调请求与令牌响应。全部可单测，不碰网络。
/// </summary>
public static class GoogleOAuth
{
    public const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";

    /// <summary>
    /// 申请的权限：读取日历列表 + 读写日程（不含删除日历、修改共享等更高权限），外加邮箱用于显示已连接账户。
    /// </summary>
    public static readonly string[] Scopes =
    [
        "openid",
        "email",
        "https://www.googleapis.com/auth/calendar.calendarlist.readonly",
        "https://www.googleapis.com/auth/calendar.events"
    ];

    public static string CreateCodeVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string CreateState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static string ComputeCodeChallenge(string codeVerifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(codeVerifier);
        return Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
    }

    public static string BuildAuthorizationUrl(string clientId, string redirectUri, string codeChallenge, string state)
    {
        var query = new (string Key, string Value)[]
        {
            ("client_id", clientId),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", string.Join(' ', Scopes)),
            ("code_challenge", codeChallenge),
            ("code_challenge_method", "S256"),
            ("state", state),
            // offline + consent：确保首次授权一定返回 refresh_token，之后后台静默续期
            ("access_type", "offline"),
            ("prompt", "consent")
        };
        return AuthorizationEndpoint + "?" + string.Join('&',
            query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
    }

    /// <summary>
    /// 解析浏览器回调到本机回环端口的 HTTP 请求行，例如 "GET /?code=xx&amp;state=yy HTTP/1.1"。
    /// 只接受根路径 "/" 的 GET 请求（favicon 等其它请求返回 null）。
    /// </summary>
    public static OAuthRedirectResult? ParseRedirectRequestLine(string? requestLine)
    {
        if (string.IsNullOrWhiteSpace(requestLine))
            return null;

        string[] parts = requestLine.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.OrdinalIgnoreCase))
            return null;

        string target = parts[1];
        int q = target.IndexOf('?');
        string path = q >= 0 ? target[..q] : target;
        if (path != "/")
            return null;

        var values = ParseQuery(q >= 0 ? target[(q + 1)..] : string.Empty);
        values.TryGetValue("code", out string? code);
        values.TryGetValue("state", out string? state);
        values.TryGetValue("error", out string? error);
        if (string.IsNullOrEmpty(code) && string.IsNullOrEmpty(error))
            return null;

        return new OAuthRedirectResult(code, state, error);
    }

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair[..eq] : pair;
            string value = eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            key = Uri.UnescapeDataString(key.Replace('+', ' '));
            value = Uri.UnescapeDataString(value.Replace('+', ' '));
            result.TryAdd(key, value);
        }
        return result;
    }

    public static OAuthTokenResponse ParseTokenResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? error = GetString(root, "error");
            if (!string.IsNullOrEmpty(error))
            {
                return new OAuthTokenResponse(null, null, 0, null, error, GetString(root, "error_description"));
            }

            int expiresIn = root.TryGetProperty("expires_in", out var exp) && exp.TryGetInt32(out int e) ? e : 3600;
            return new OAuthTokenResponse(
                GetString(root, "access_token"),
                GetString(root, "refresh_token"),
                expiresIn,
                GetString(root, "id_token"),
                null,
                null);
        }
        catch (JsonException)
        {
            return new OAuthTokenResponse(null, null, 0, null, "invalid_response", "令牌服务器返回了无法解析的内容");
        }
    }

    /// <summary>
    /// 只用于界面显示“已连接 xxx@gmail.com”：取 id_token 载荷里的 email，不做签名校验，不用于任何鉴权判断。
    /// </summary>
    public static string? TryReadEmailFromIdToken(string? idToken)
    {
        if (string.IsNullOrWhiteSpace(idToken))
            return null;
        string[] parts = idToken.Split('.');
        if (parts.Length < 2)
            return null;
        try
        {
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            return GetString(doc.RootElement, "email");
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var v) &&
        v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed record OAuthRedirectResult(string? Code, string? State, string? Error);

public sealed record OAuthTokenResponse(
    string? AccessToken,
    string? RefreshToken,
    int ExpiresInSeconds,
    string? IdToken,
    string? Error,
    string? ErrorDescription)
{
    public bool IsSuccess => Error == null && !string.IsNullOrEmpty(AccessToken);
}

/// <summary>
/// 一次性本机回环授权接收器：在 127.0.0.1 的随机空闲端口上等浏览器把授权码送回来。
/// 用 TcpListener 自己解析请求行，不走 http.sys（HttpListener 监听 127.0.0.1 需要管理员 URL ACL）。
/// </summary>
public sealed class LoopbackAuthReceiver : IDisposable
{
    private readonly TcpListener _listener;

    public LoopbackAuthReceiver()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    public string RedirectUri => $"http://127.0.0.1:{Port}/";

    public async Task<OAuthRedirectResult> WaitForRedirectAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            using TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();

            string? requestLine = await ReadRequestLineAsync(stream, cancellationToken).ConfigureAwait(false);
            var result = GoogleOAuth.ParseRedirectRequestLine(requestLine);
            if (result == null)
            {
                await WriteResponseAsync(stream, "404 Not Found", string.Empty, cancellationToken).ConfigureAwait(false);
                continue;
            }

            bool ok = string.IsNullOrEmpty(result.Error);
            string html = BuildResultPage(ok);
            await WriteResponseAsync(stream, "200 OK", html, cancellationToken).ConfigureAwait(false);
            return result;
        }
    }

    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var buffer = new byte[8192];
        int total = 0;
        try
        {
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(total), timeout.Token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                int lineEnd = Array.IndexOf(buffer, (byte)'\n', 0, total);
                if (lineEnd >= 0)
                    return Encoding.ASCII.GetString(buffer, 0, lineEnd).TrimEnd('\r');
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        return null;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status, string html, CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes(html);
        string header =
            $"HTTP/1.1 {status}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n";
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), cancellationToken).ConfigureAwait(false);
            if (body.Length > 0)
                await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // 浏览器提前断开不影响授权结果
        }
    }

    private static string BuildResultPage(bool ok)
    {
        string title = ok ? "已连接 Google 日历" : "未完成授权";
        string detail = ok ? "可以关闭这个页面，回到 DeskCorral。" : "授权被取消或失败，请回到 DeskCorral 重试。";
        return "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>DeskCorral</title>" +
               "<style>body{margin:0;height:100vh;display:flex;align-items:center;justify-content:center;" +
               "font-family:'Segoe UI Variable Text','Segoe UI','Microsoft YaHei UI',sans-serif;background:#16181d;color:#f5f6f8}" +
               "main{text-align:center}h1{font-size:20px;font-weight:600;margin:0 0 8px}p{margin:0;color:#a8a8b0;font-size:14px}</style>" +
               $"</head><body><main><h1>{title}</h1><p>{detail}</p></main></body></html>";
    }

    public void Dispose()
    {
        try { _listener.Stop(); } catch (SocketException) { }
    }
}
