using System.IO;

namespace DeskCorral.Services;

/// <summary>
/// 文件夹传送门（FolderPortal）运行态子目录导航栈（纯逻辑，可单测）。
/// 仅在内存中保存相对子目录层级，绝不覆写用户持久化配置的 Data.PortalPath 根目录。
/// </summary>
public sealed class PortalNavigationState
{
    public const int MaxDepth = 16;

    private readonly List<(string DisplayName, string FullPath)> _stack = [];
    private string _rootPath = string.Empty;

    public string RootPath => _rootPath;
    public int Depth => _stack.Count;
    public bool IsInSubfolder => _stack.Count > 0;

    public void Reset(string? configuredRoot)
    {
        _rootPath = NormalizeDirPath(configuredRoot);
        _stack.Clear();
    }

    public string GetCurrentDirectory(string? configuredRoot)
    {
        string normalizedRoot = NormalizeDirPath(configuredRoot);
        if (!string.Equals(_rootPath, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            _rootPath = normalizedRoot;
            _stack.Clear();
        }

        return _stack.Count > 0 ? _stack[^1].FullPath : _rootPath;
    }

    public List<string> GetTitles()
    {
        var titles = new List<string>(_stack.Count);
        for (int i = 0; i < _stack.Count; i++)
        {
            titles.Add(_stack[i].DisplayName);
        }
        return titles;
    }

    public bool TryEnter(string? displayName, string? targetDirectoryPath, Func<string, bool>? directoryExists = null)
    {
        if (_stack.Count >= MaxDepth || string.IsNullOrWhiteSpace(targetDirectoryPath))
            return false;

        string normalizedTarget = NormalizeDirPath(targetDirectoryPath);
        if (string.IsNullOrEmpty(normalizedTarget))
            return false;

        Func<string, bool> existsFn = directoryExists ?? Directory.Exists;
        if (!existsFn(normalizedTarget))
            return false;

        string current = _stack.Count > 0 ? _stack[^1].FullPath : _rootPath;
        if (string.Equals(current, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            return false;

        // 防止通过 .lnk 快捷方式跳回当前栈内已有祖先造成符号链接/循环导航
        for (int i = 0; i < _stack.Count; i++)
        {
            if (string.Equals(_stack[i].FullPath, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (string.Equals(_rootPath, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            return false;

        string label = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileName(normalizedTarget)
            : displayName.Trim();
        if (string.IsNullOrEmpty(label))
            label = normalizedTarget;

        _stack.Add((label, normalizedTarget));
        return true;
    }

    public bool TryNavigateUp()
    {
        if (_stack.Count == 0)
            return false;

        _stack.RemoveAt(_stack.Count - 1);
        return true;
    }

    public bool TryNavigateToLevel(int level)
    {
        int clamped = Math.Clamp(level, 0, _stack.Count);
        if (clamped == _stack.Count)
            return false;

        _stack.RemoveRange(clamped, _stack.Count - clamped);
        return true;
    }

    /// <summary>
    /// 外部删改目录后从栈顶向下核验目录是否存在，自动回退至最近有效上级直至根目录。
    /// 返回 true 表示栈发生了回退调整。
    /// </summary>
    public bool ReconcileExistingDirectory(Func<string, bool>? directoryExists = null)
    {
        if (_stack.Count == 0)
            return false;

        Func<string, bool> existsFn = directoryExists ?? Directory.Exists;
        bool changed = false;
        while (_stack.Count > 0 && !existsFn(_stack[^1].FullPath))
        {
            _stack.RemoveAt(_stack.Count - 1);
            changed = true;
        }
        return changed;
    }

    private static string NormalizeDirPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        try
        {
            string trimmed = path.Trim();
            string full = Path.GetFullPath(trimmed);
            // 保留盘符根目录如 C:\，去除其他末尾斜杠
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return full;
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim();
        }
    }
}
