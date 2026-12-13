using System.IO;
using System.Text;
using System.Text.Json;
using DeskCorral.Native;

namespace DeskCorral.Services;

/// <summary>Google 日历的敏感凭据：OAuth 客户端 + 刷新令牌。</summary>
public sealed class GoogleCalendarCredentials
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string? RefreshToken { get; set; }
    public string? AccountEmail { get; set; }

    public bool HasClient => !string.IsNullOrWhiteSpace(ClientId);
    public bool HasRefreshToken => !string.IsNullOrWhiteSpace(RefreshToken);
}

/// <summary>
/// 凭据持久化：JSON → DPAPI（当前用户）加密 → %AppData%\DeskCorral\google-calendar.dat。
/// 不进 config.json，导出/便携备份不会带出；换电脑或换账户后无法解密，视为未连接。
/// </summary>
public sealed class GoogleCalendarCredentialStore
{
    public const string FileName = "google-calendar.dat";
    // 附加熵沿用改名前的字符串：改动它会让已保存的凭据全部无法解密
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OpenFences.GoogleCalendar.v1");

    private readonly string _path;

    public GoogleCalendarCredentialStore(string configDirectory)
    {
        _path = Path.Combine(configDirectory, FileName);
    }

    public string FilePath => _path;

    public GoogleCalendarCredentials Load()
    {
        try
        {
            if (!File.Exists(_path))
                return new GoogleCalendarCredentials();
            byte[]? plain = DpapiProtector.TryUnprotect(File.ReadAllBytes(_path), Entropy);
            return plain == null ? new GoogleCalendarCredentials() : Deserialize(plain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new GoogleCalendarCredentials();
        }
    }

    public void Save(GoogleCalendarCredentials credentials)
    {
        byte[] cipher = DpapiProtector.Protect(Serialize(credentials), Entropy);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.WriteAllBytes(temp, cipher);
        File.Move(temp, _path, overwrite: true);
    }

    public void Delete()
    {
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static byte[] Serialize(GoogleCalendarCredentials c)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("clientId", c.ClientId ?? string.Empty);
            w.WriteString("clientSecret", c.ClientSecret ?? string.Empty);
            if (!string.IsNullOrEmpty(c.RefreshToken)) w.WriteString("refreshToken", c.RefreshToken);
            if (!string.IsNullOrEmpty(c.AccountEmail)) w.WriteString("accountEmail", c.AccountEmail);
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static GoogleCalendarCredentials Deserialize(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new GoogleCalendarCredentials
        {
            ClientId = Read(root, "clientId") ?? string.Empty,
            ClientSecret = Read(root, "clientSecret") ?? string.Empty,
            RefreshToken = Read(root, "refreshToken"),
            AccountEmail = Read(root, "accountEmail")
        };
    }

    private static string? Read(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
