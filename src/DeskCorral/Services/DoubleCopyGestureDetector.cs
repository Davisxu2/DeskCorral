namespace DeskCorral.Services;

/// <summary>
/// 双击 Ctrl+C 手势纯状态机与可翻译文本过滤（无 Win32 依赖，供运行期与单元测试共用）。
/// </summary>
public sealed class DoubleCopyGestureDetector
{
    public const long MinIntervalMs = 65;
    public const long MaxIntervalMs = 500;
    public const long SelfCopySuppressWindowMs = 350;
    public const int MaxTextLength = 2000;

    private long _firstCopyTickMs;
    private long _selfCopySuppressUntilMs;
    private uint _lastSequence;

    public void SuppressSelfCopy(long nowTickMs)
    {
        _selfCopySuppressUntilMs = nowTickMs + SelfCopySuppressWindowMs;
        _firstCopyTickMs = 0;
    }

    public void Reset()
    {
        _firstCopyTickMs = 0;
        _lastSequence = 0;
    }

    /// <summary>
    /// 收到 WM_CLIPBOARDUPDATE 时推进状态机。
    /// 返回 true 表示检测到有效双击 Ctrl+C 手势。
    /// </summary>
    public bool OnClipboardUpdated(long nowTickMs, uint sequenceNumber, bool isCtrlOnlyDown)
    {
        if (sequenceNumber != 0 && sequenceNumber == _lastSequence)
            return false;

        if (sequenceNumber != 0)
            _lastSequence = sequenceNumber;

        if (nowTickMs <= _selfCopySuppressUntilMs)
        {
            _firstCopyTickMs = 0;
            return false;
        }

        if (!isCtrlOnlyDown)
        {
            _firstCopyTickMs = 0;
            return false;
        }

        if (_firstCopyTickMs > 0)
        {
            long delta = nowTickMs - _firstCopyTickMs;
            if (delta >= 0 && delta < MinIntervalMs)
            {
                // 过滤富文本程序单次复制连续提交多种格式导致的 <65ms 连发通知，保留首次时间
                return false;
            }

            if (delta >= MinIntervalMs && delta <= MaxIntervalMs)
            {
                _firstCopyTickMs = 0;
                return true;
            }
        }

        _firstCopyTickMs = nowTickMs;
        return false;
    }

    /// <summary>
    /// 判断剪贴板或用户输入文本是否适合作为翻译内容（过滤纯数字、单标点、超长文本与本地/UNC 文件路径）。
    /// </summary>
    public static bool IsTranslatableText(string? raw, out string trimmed)
    {
        trimmed = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string candidate = raw.Trim();
        if (candidate.Length == 0 || candidate.Length > MaxTextLength)
            return false;

        if (LooksLikeFileSystemPath(candidate))
            return false;

        bool hasLetterOrCjk = false;
        foreach (char c in candidate)
        {
            if (char.IsLetter(c))
            {
                hasLetterOrCjk = true;
                break;
            }
        }

        if (!hasLetterOrCjk)
            return false;

        trimmed = candidate;
        return true;
    }

    private static bool LooksLikeFileSystemPath(string text)
    {
        if (text.IndexOfAny(['\r', '\n']) >= 0)
            return false;

        // Windows 盘符路径 (C:\... 或 C:/...)
        if (text.Length >= 3 &&
            char.IsAsciiLetter(text[0]) &&
            text[1] == ':' &&
            (text[2] == '\\' || text[2] == '/'))
        {
            return true;
        }

        // UNC 网络路径 (\\server\share...)
        if (text.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        return false;
    }
}
