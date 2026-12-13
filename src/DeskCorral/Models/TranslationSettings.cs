namespace DeskCorral.Models;

/// <summary>
/// 随手译服务通道
/// </summary>
public enum TranslationProvider
{
    /// <summary>免配置免费直连通道（内置词典 + 多级公共翻译回退）</summary>
    FreeBuiltIn = 0,

    /// <summary>OpenAI 兼容大模型接口（DeepSeek / 豆包 Ark / 硅基流动 / 通义千问 / 本地 Ollama）</summary>
    OpenAiCompatible = 1,

    /// <summary>有道智云 API v3</summary>
    YoudaoCloud = 2,

    /// <summary>腾讯云机器翻译 TMT v3</summary>
    TencentTmt = 3
}

/// <summary>
/// 超轻量“随手译”持久化配置（默认关闭，未启用时不加载网络栈或监听剪贴板）
/// </summary>
public sealed class TranslationSettings
{
    public const string DefaultOpenAiEndpoint = "https://api.deepseek.com/v1";
    public const string DefaultOpenAiModel = "deepseek-chat";
    public const string DefaultTencentRegion = "ap-guangzhou";
    public const string DefaultPopupHotkey = "Alt+D";
    private const int MaxFieldLength = 512;

    /// <summary>总开关：默认关闭，未开启时严格零内存与零监听</summary>
    public bool Enabled { get; set; }

    /// <summary>选中文字连按两次 Ctrl+C 弹出极简译文浮窗</summary>
    public bool EnableDoubleCopyPopup { get; set; } = true;

    /// <summary>在跨围栏快搜中支持 fy/tr/? 前缀及无本地命中时自动翻译</summary>
    public bool EnableQuickSearchIntegration { get; set; } = true;

    /// <summary>是否启用独立全局翻译热键</summary>
    public bool EnablePopupHotkey { get; set; }

    /// <summary>独立翻译热键组合（默认 "Alt+D"）</summary>
    public string PopupHotkey { get; set; } = DefaultPopupHotkey;

    /// <summary>翻译通道</summary>
    public TranslationProvider Provider { get; set; } = TranslationProvider.FreeBuiltIn;

    public string OpenAiEndpoint { get; set; } = DefaultOpenAiEndpoint;
    public string OpenAiApiKey { get; set; } = string.Empty;
    public string OpenAiModel { get; set; } = DefaultOpenAiModel;

    public string YoudaoAppKey { get; set; } = string.Empty;
    public string YoudaoAppSecret { get; set; } = string.Empty;

    public string TencentSecretId { get; set; } = string.Empty;
    public string TencentSecretKey { get; set; } = string.Empty;
    public string TencentRegion { get; set; } = DefaultTencentRegion;

    public void Normalize()
    {
        if (!Enum.IsDefined(Provider))
            Provider = TranslationProvider.FreeBuiltIn;

        PopupHotkey = CleanField(PopupHotkey, DefaultPopupHotkey);
        OpenAiEndpoint = CleanField(OpenAiEndpoint, DefaultOpenAiEndpoint);
        OpenAiApiKey = CleanField(OpenAiApiKey, string.Empty);
        OpenAiModel = CleanField(OpenAiModel, DefaultOpenAiModel);
        YoudaoAppKey = CleanField(YoudaoAppKey, string.Empty);
        YoudaoAppSecret = CleanField(YoudaoAppSecret, string.Empty);
        TencentSecretId = CleanField(TencentSecretId, string.Empty);
        TencentSecretKey = CleanField(TencentSecretKey, string.Empty);
        TencentRegion = CleanField(TencentRegion, DefaultTencentRegion);
    }

    private static string CleanField(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        string trimmed = raw.Trim();
        return trimmed.Length > MaxFieldLength ? trimmed[..MaxFieldLength] : trimmed;
    }
}
