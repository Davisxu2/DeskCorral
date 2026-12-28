using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;
using DeskCorral.Views.Controls;

namespace DeskCorral.Views;

public partial class FenceWindow
{
    private void InitializeMemoView()
    {
        ApplyMemoFontSize(Data.MemoFontSize, persist: false);
        RefreshMemoModeUi();
        RefreshMemoAttachments();
    }

    /// <summary>供外部 CLI/IPC 增删改待办后同步刷新备忘录视图。</summary>
    public void RefreshMemoFromExternal()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;
        RefreshMemoModeUi();
        RefreshMemoAttachments();
    }

    /// <summary>
    /// Spotlight 全局快搜联动：定位并聚焦到备忘录的指定待办项或匹配文本片段。
    /// </summary>
    public void FocusMemoTarget(string? memoItemId, string? highlightText)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            if (!string.IsNullOrWhiteSpace(memoItemId))
            {
                var model = Data.MemoChecklist.FirstOrDefault(i => string.Equals(i.Id, memoItemId, StringComparison.Ordinal));
                if (model != null)
                {
                    bool needRebuild = false;
                    if (model.IsCompleted && Data.MemoHideCompleted)
                    {
                        Data.MemoHideCompleted = false;
                        needRebuild = true;
                        _manager.SaveContent();
                    }
                    if (!string.IsNullOrEmpty(_memoSearchQuery))
                    {
                        _memoSearchQuery = string.Empty;
                        _memoView.SetSearchBarVisible(false);
                        needRebuild = true;
                    }
                    if (needRebuild)
                    {
                        RebuildMemoChecklistViewModels();
                    }

                    var targetVm = _memoChecklistRows.FirstOrDefault(r => string.Equals(r.Model.Id, memoItemId, StringComparison.Ordinal));
                    if (targetVm != null)
                    {
                        HighlightChecklistRowTemporarily(targetVm);
                        _memoView.FocusChecklistRow(targetVm, caretAtEnd: true);
                        return;
                    }
                }
            }

            Dispatcher.BeginInvoke(() => _memoView.NewTodoInputBox.Focus(), DispatcherPriority.Input);
            return;
        }

        // 纯文本模式：聚焦编辑器并自动选中匹配片段
        Dispatcher.BeginInvoke(() =>
        {
            var editor = _memoView.MemoEditorBox;
            editor.Focus();
            Keyboard.Focus(editor);
            string text = editor.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(highlightText))
            {
                int idx = text.IndexOf(highlightText, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    editor.Select(idx, highlightText.Length);
                    ScrollEditorToCharacter(editor, idx);
                    return;
                }
            }
            editor.CaretIndex = text.Length;
        }, DispatcherPriority.Input);
    }

    private void HighlightChecklistRowTemporarily(MemoChecklistItemViewModel row)
    {
        if (_highlightedMemoRow != null)
        {
            _highlightedMemoRow.IsHighlighted = false;
        }
        _highlightedMemoRow = row;
        row.IsHighlighted = true;

        _memoHighlightTimer?.Stop();
        _memoHighlightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _memoHighlightTimer.Tick += (_, _) =>
        {
            _memoHighlightTimer?.Stop();
            if (_highlightedMemoRow != null)
            {
                _highlightedMemoRow.IsHighlighted = false;
                _highlightedMemoRow = null;
            }
        };
        _memoHighlightTimer.Start();
    }

    private static void ScrollEditorToCharacter(TextBox editor, int charIndex)
    {
        try
        {
            int line = editor.GetLineIndexFromCharacterIndex(Math.Clamp(charIndex, 0, editor.Text.Length));
            if (line >= 0)
            {
                editor.ScrollToLine(line);
            }
        }
        catch
        {
            // ignore layout timing
        }
    }

    private void RefreshMemoModeUi()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        bool isChecklist = Data.MemoMode == MemoMode.Checklist;
        _memoView.MemoPlainTextGrid.Visibility = isChecklist ? Visibility.Collapsed : Visibility.Visible;
        _memoView.MemoChecklistGrid.Visibility = isChecklist ? Visibility.Visible : Visibility.Collapsed;

        _suppressMemoSync = true;
        try
        {
            if (isChecklist)
            {
                RebuildMemoChecklistViewModels();
            }
            else
            {
                _memoView.MemoEditorBox.Text = Data.MemoText ?? string.Empty;
                UpdateMemoPlaceholderVisibility();
                UpdatePlainTextFooterStats();
            }
        }
        finally
        {
            _suppressMemoSync = false;
        }

        if (_memoView.IsSearchBarVisible)
        {
            ApplyMemoSearch(_memoSearchQuery, autoSelectFirst: false);
        }

        UpdateHeaderMetadata();
    }

    private void RebuildMemoChecklistViewModels()
    {
        _memoChecklistRows.Clear();
        double fontSize = Math.Clamp(Data.MemoFontSize, 11.5, 22.0);
        var ordered = MemoHelper.BuildVisibleChecklist(
            Data.MemoChecklist,
            Data.MemoAutoSortCompletedToBottom,
            Data.MemoHideCompleted,
            _memoSearchQuery);

        bool isLight = _isLightSurfaceApplied == true;
        foreach (var item in ordered)
        {
            _memoChecklistRows.Add(new MemoChecklistItemViewModel
            {
                Model = item,
                FontSize = fontSize,
                IsLightSurface = isLight
            });
        }
        UpdateMemoChecklistEmptyAndFooter();
    }

    private void UpdateMemoChecklistEmptyAndFooter()
    {
        if (_memoView == null) return;
        int totalAll = Data.MemoChecklist.Count;
        int visibleCount = _memoChecklistRows.Count;
        int completed = Data.MemoChecklist.Count(i => i.IsCompleted);
        bool hasSearch = !string.IsNullOrWhiteSpace(_memoSearchQuery);

        if (visibleCount == 0)
        {
            _memoView.MemoChecklistEmptyHint.Text = hasSearch
                ? $"未找到包含 \"{_memoSearchQuery.Trim()}\" 的待办"
                : (totalAll > 0 && Data.MemoHideCompleted && completed == totalAll)
                    ? $"全部 {totalAll} 项待办已完成（已隐藏，点击右下角进度显示）"
                    : "暂无待办事项，在下方输入并回车添加";
            _memoView.MemoChecklistEmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            _memoView.MemoChecklistEmptyHint.Visibility = Visibility.Collapsed;
        }

        _memoView.ChecklistProgressButton.Visibility = totalAll > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (totalAll > 0)
        {
            int hiddenCompleted = Data.MemoHideCompleted && !hasSearch ? completed : 0;
            _memoView.ChecklistProgressText.Text = hiddenCompleted > 0
                ? $"{completed}/{totalAll} · 隐{hiddenCompleted}"
                : $"{completed}/{totalAll}";
            _memoView.ChecklistProgressButton.ToolTip = Data.MemoHideCompleted
                ? $"已完成 {completed}/{totalAll}（已隐藏已完成项，点击重新显示）"
                : $"已完成 {completed}/{totalAll}（点击隐藏已完成项）";
        }
        _memoView.ClearCompletedTodoButton.Visibility = completed > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateMemoPlaceholderVisibility()
    {
        if (_memoView == null) return;
        _memoView.MemoPlaceholderText.Visibility = string.IsNullOrEmpty(_memoView.MemoEditorBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdatePlainTextFooterStats()
    {
        if (_memoView == null) return;
        var stats = MemoHelper.GetPlainTextStats(Data.MemoText);
        _memoView.PlainTextStatsText.Text = stats.TotalChars == 0
            ? "Ctrl+F 搜索 · Ctrl+Shift+T 时间"
            : $"{stats.NonWhitespaceChars} 字 · {stats.LineCount} 行";

        string updated = MemoHelper.FormatUpdatedAt(Data.MemoUpdatedAtUtc);
        _memoView.PlainTextUpdatedText.Text = string.IsNullOrEmpty(updated) ? string.Empty : updated;
    }

    private void TouchMemoUpdated()
    {
        Data.MemoUpdatedAtUtc = DateTime.UtcNow;
        if (Data.MemoMode == MemoMode.PlainText)
        {
            UpdatePlainTextFooterStats();
        }
    }

    private void ApplyMemoFontSize(double size, bool persist)
    {
        double clamped = Math.Clamp(Math.Round(size * 2.0) / 2.0, 11.5, 22.0);
        Data.MemoFontSize = clamped;
        if (_memoView != null)
        {
            _memoView.MemoEditorBox.FontSize = clamped;
            _memoView.MemoPlaceholderText.FontSize = clamped;
        }
        foreach (var vm in _memoChecklistRows)
        {
            vm.FontSize = clamped;
        }
        if (persist)
        {
            _manager.SaveContent();
        }
    }

    private void ToggleMemoMode()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        if (Data.MemoMode == MemoMode.PlainText)
        {
            Data.MemoText = _memoView.MemoEditorBox.Text ?? string.Empty;
            Data.MemoChecklist = MemoContentConverter.TextToChecklist(Data.MemoText);
            Data.MemoMode = MemoMode.Checklist;
        }
        else
        {
            if (Data.TodoSyncLink != null && !ConfirmDialog.Confirm(
                "切换后本机将退出这份同步，其他电脑保留待办。转回清单时截止日、提醒、优先级和置顶会丢失。",
                "切换为纯文本便签", owner: this, confirmText: "退出并切换")) return;
            MemoContentConverter.SwitchToPlainText(Data);
        }

        TouchMemoUpdated();
        RefreshMemoModeUi();
        PlayBadgeTwinkle();
        _manager.SaveContent();
        _manager.RefreshTodoSyncSettings();
    }

    private void ToggleMemoSearchBar(bool? forceVisible = null)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        if (!IsCurrentlyExpanded && forceVisible != false)
        {
            ExpandForProgrammaticAction();
        }

        bool next = forceVisible ?? !_memoView.IsSearchBarVisible;
        bool isPlainText = Data.MemoMode == MemoMode.PlainText;
        _memoView.SetSearchBarVisible(next, focus: next, showNavButtons: next && isPlainText);
        if (!next)
        {
            OnMemoSearchClosed();
        }
        else
        {
            ApplyMemoSearch(_memoView.MemoSearchInputBox.Text ?? string.Empty, autoSelectFirst: false);
        }
    }

    private void OnMemoSearchQueryChanged(string query) => ApplyMemoSearch(query, autoSelectFirst: true);

    private void ApplyMemoSearch(string query, bool autoSelectFirst)
    {
        if (_memoView == null || Data.Kind != FenceKind.Memo) return;
        _memoSearchQuery = query ?? string.Empty;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            RebuildMemoChecklistViewModels();
            string meta = string.IsNullOrWhiteSpace(_memoSearchQuery)
                ? string.Empty
                : $"{_memoChecklistRows.Count} 项";
            _memoView.UpdateSearchMeta(meta, showNavButtons: false);
            return;
        }

        _memoTextMatches = MemoHelper.FindAllTextMatches(Data.MemoText, _memoSearchQuery);
        if (_memoTextMatches.Count == 0)
        {
            _memoSearchMatchIndex = -1;
            string meta = string.IsNullOrWhiteSpace(_memoSearchQuery) ? string.Empty : "0/0";
            _memoView.UpdateSearchMeta(meta, showNavButtons: false);
            return;
        }

        if (autoSelectFirst || _memoSearchMatchIndex < 0 || _memoSearchMatchIndex >= _memoTextMatches.Count)
        {
            _memoSearchMatchIndex = 0;
        }

        _memoView.UpdateSearchMeta($"{_memoSearchMatchIndex + 1}/{_memoTextMatches.Count}", showNavButtons: true);
        if (autoSelectFirst)
        {
            SelectPlainTextSearchMatch(_memoSearchMatchIndex, focusEditor: false);
        }
    }

    private void NavigateMemoSearchMatch(int delta)
    {
        if (_memoView == null || Data.Kind != FenceKind.Memo) return;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            if (_memoChecklistRows.Count > 0 && delta > 0)
            {
                _memoView.FocusChecklistRow(_memoChecklistRows[0], caretAtEnd: true);
            }
            return;
        }

        if (_memoTextMatches.Count == 0) return;
        _memoSearchMatchIndex = (_memoSearchMatchIndex + delta + _memoTextMatches.Count) % _memoTextMatches.Count;
        _memoView.UpdateSearchMeta($"{_memoSearchMatchIndex + 1}/{_memoTextMatches.Count}", showNavButtons: true);
        SelectPlainTextSearchMatch(_memoSearchMatchIndex, focusEditor: false);
    }

    private void SelectPlainTextSearchMatch(int matchIndex, bool focusEditor)
    {
        if (_memoView == null || matchIndex < 0 || matchIndex >= _memoTextMatches.Count) return;
        var m = _memoTextMatches[matchIndex];
        var editor = _memoView.MemoEditorBox;
        if (m.StartIndex + m.Length <= editor.Text.Length)
        {
            editor.Select(m.StartIndex, m.Length);
            ScrollEditorToCharacter(editor, m.StartIndex);
            if (focusEditor)
            {
                editor.Focus();
            }
        }
    }

    private void OnMemoSearchClosed()
    {
        _memoSearchQuery = string.Empty;
        _memoTextMatches.Clear();
        _memoSearchMatchIndex = -1;
        if (Data.Kind == FenceKind.Memo && Data.MemoMode == MemoMode.Checklist)
        {
            RebuildMemoChecklistViewModels();
        }
    }

    private void OnMemoModeToggleClick(object sender, RoutedEventArgs e) => ToggleMemoMode();

    private void OnMemoPlainTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressMemoSync || Data.Kind != FenceKind.Memo || _memoView == null) return;
        Data.MemoText = _memoView.MemoEditorBox.Text ?? string.Empty;
        UpdateMemoPlaceholderVisibility();
        TouchMemoUpdated();
        if (_memoView.IsSearchBarVisible && !string.IsNullOrEmpty(_memoSearchQuery))
        {
            ApplyMemoSearch(_memoSearchQuery, autoSelectFirst: false);
        }
        _manager.SaveContent();
    }

    private void InsertMemoTimestamp()
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.PlainText || _memoView == null)
            return;

        var editor = _memoView.MemoEditorBox;
        string snippet = MemoHelper.FormatTimestampSnippet() + " ";
        int caret = Math.Clamp(editor.CaretIndex, 0, editor.Text.Length);
        string current = editor.Text ?? string.Empty;

        int selStart = editor.SelectionLength > 0 ? editor.SelectionStart : caret;
        int selLen = editor.SelectionLength;
        string updated = current.Remove(selStart, selLen).Insert(selStart, snippet);

        editor.Text = updated;
        editor.CaretIndex = selStart + snippet.Length;
        editor.Focus();
    }

    private void OnInsertTimestampClick(object sender, RoutedEventArgs e) => InsertMemoTimestamp();

    private void OnCopyMemoContentClick(object sender, RoutedEventArgs e) => CopyMemoContent(asMarkdown: false);

    private void CopyMemoContent(bool asMarkdown)
    {
        if (Data.Kind != FenceKind.Memo) return;
        string content = asMarkdown
            ? MemoHelper.FormatAsMarkdown(Data)
            : MemoHelper.FormatAsPlainText(Data);
        if (TrySetClipboardText(content))
        {
            _memoView?.FlashCopySuccess();
        }
    }

    private static bool TrySetClipboardText(string text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text ?? string.Empty);
                return true;
            }
            catch
            {
                System.Threading.Thread.Sleep(25);
            }
        }
        return false;
    }

    private void ExportMemoToFile(bool asMarkdown)
    {
        if (Data.Kind != FenceKind.Memo) return;
        string ext = asMarkdown ? ".md" : ".txt";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = asMarkdown ? "导出备忘录为 Markdown" : "导出备忘录为纯文本",
            Filter = asMarkdown
                ? "Markdown 文件 (*.md)|*.md|纯文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*"
                : "纯文本文件 (*.txt)|*.txt|Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*",
            DefaultExt = ext,
            FileName = MemoHelper.SanitizeExportFileName(Data.Title) + ext,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string content = asMarkdown
                ? MemoHelper.FormatAsMarkdown(Data)
                : MemoHelper.FormatAsPlainText(Data);
            File.WriteAllText(dialog.FileName, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _memoView?.FlashCopySuccess();
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowAlert($"导出失败：{ex.Message}", "导出备忘录", isError: true);
        }
    }

    private void ClearMemoPlainTextWithConfirm()
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.PlainText || string.IsNullOrEmpty(Data.MemoText))
            return;

        if (!ConfirmDialog.Confirm("确定清空当前便签中的所有文本吗？", "清空便签内容", confirmText: "清空", isDestructive: true))
            return;

        Data.MemoText = string.Empty;
        if (_memoView != null)
        {
            _suppressMemoSync = true;
            try
            {
                _memoView.MemoEditorBox.Clear();
                UpdateMemoPlaceholderVisibility();
            }
            finally
            {
                _suppressMemoSync = false;
            }
        }
        TouchMemoUpdated();
        _manager.SaveContent();
    }

    private void OnMemoPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Data.Kind != FenceKind.Memo || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        double delta = e.Delta > 0 ? 1.0 : -1.0;
        ApplyMemoFontSize(Data.MemoFontSize + delta, persist: true);
        e.Handled = true;
    }

    private void OnMemoEditorFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;
        _isMemoInputFocused = _memoView.IsKeyboardFocusWithin;
        ApplyVisualStyle(animate: true);
    }

    private void OnChecklistItemToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressMemoSync || Data.Kind != FenceKind.Memo) return;
        TouchMemoUpdated();
        if (Data.MemoAutoSortCompletedToBottom || Data.MemoHideCompleted)
        {
            RebuildMemoChecklistViewModels();
        }
        else
        {
            UpdateMemoChecklistEmptyAndFooter();
        }
        _manager.SaveContent();
    }

    private long _lastChecklistInput = -10000;
    public bool IsEditingChecklist => _isContextMenuOpen || OwnedWindows.Count > 0 ||
        Environment.TickCount64 - _lastChecklistInput < 10000;

    private void OnNewTodoInputChanged(object sender, TextChangedEventArgs e) => _lastChecklistInput = Environment.TickCount64;

    private void OnChecklistItemTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressMemoSync || Data.Kind != FenceKind.Memo) return;
        _lastChecklistInput = Environment.TickCount64;
        TouchMemoUpdated();
        _manager.SaveContent();
    }

    private void OnChecklistItemKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.DataContext is not MemoChecklistItemViewModel vm || _memoView == null)
            return;

        int visibleIndex = _memoChecklistRows.IndexOf(vm);

        if (e.Key == Key.Enter)
        {
            // 空行回车直接切到底部新增框，非空行回车在紧下方插入一条新待办并自动聚焦
            if (string.IsNullOrWhiteSpace(tb.Text))
            {
                _memoView.NewTodoInputBox.Focus();
                e.Handled = true;
                return;
            }

            InsertChecklistItemAfter(vm);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back && string.IsNullOrEmpty(tb.Text))
        {
            MemoChecklistItemViewModel? nextFocus = null;
            if (visibleIndex > 0)
                nextFocus = _memoChecklistRows[visibleIndex - 1];
            else if (visibleIndex >= 0 && visibleIndex + 1 < _memoChecklistRows.Count)
                nextFocus = _memoChecklistRows[visibleIndex + 1];

            RemoveChecklistItem(vm);
            if (nextFocus != null)
            {
                _memoView.FocusChecklistRow(nextFocus, caretAtEnd: true);
            }
            else
            {
                _memoView.NewTodoInputBox.Focus();
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && visibleIndex > 0)
        {
            int currentLine = tb.GetLineIndexFromCharacterIndex(tb.CaretIndex);
            if (currentLine <= 0)
            {
                _memoView.FocusChecklistRow(_memoChecklistRows[visibleIndex - 1], caretAtEnd: true);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Down && visibleIndex >= 0)
        {
            int currentLine = tb.GetLineIndexFromCharacterIndex(tb.CaretIndex);
            int lastLine = Math.Max(0, tb.LineCount - 1);
            if (currentLine >= lastLine)
            {
                if (visibleIndex + 1 < _memoChecklistRows.Count)
                {
                    _memoView.FocusChecklistRow(_memoChecklistRows[visibleIndex + 1], caretAtEnd: true);
                }
                else
                {
                    _memoView.NewTodoInputBox.Focus();
                }
                e.Handled = true;
            }
        }
    }

    private void InsertChecklistItemAfter(MemoChecklistItemViewModel anchor)
    {
        if (_memoView == null) return;
        var model = new MemoChecklistItem
        {
            Text = string.Empty,
            IsCompleted = false,
            IsPinned = anchor.IsPinned
        };

        int dataIdx = Data.MemoChecklist.IndexOf(anchor.Model);
        if (dataIdx >= 0 && dataIdx < Data.MemoChecklist.Count)
            Data.MemoChecklist.Insert(dataIdx + 1, model);
        else
            Data.MemoChecklist.Add(model);

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveContent();

        var newVm = _memoChecklistRows.FirstOrDefault(r => ReferenceEquals(r.Model, model));
        if (newVm != null)
        {
            _memoView.FocusChecklistRow(newVm, caretAtEnd: false);
        }
    }

    private void OnMemoMultilinePasted(string pastedText, MemoChecklistItemViewModel? sourceVm)
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.Checklist || _memoView == null)
            return;

        var parsed = MemoHelper.SplitLinesToChecklistItems(pastedText);
        if (parsed.Count == 0) return;

        if (sourceVm != null)
        {
            int dataIdx = Data.MemoChecklist.IndexOf(sourceVm.Model);
            bool replaceEmpty = string.IsNullOrWhiteSpace(sourceVm.Text);
            if (replaceEmpty && dataIdx >= 0)
            {
                sourceVm.Model.Text = parsed[0].Text;
                sourceVm.Model.IsCompleted = parsed[0].IsCompleted;
                for (int i = 1; i < parsed.Count; i++)
                {
                    parsed[i].IsPinned = sourceVm.IsPinned;
                    Data.MemoChecklist.Insert(dataIdx + i, parsed[i]);
                }
            }
            else if (dataIdx >= 0)
            {
                for (int i = 0; i < parsed.Count; i++)
                {
                    parsed[i].IsPinned = sourceVm.IsPinned;
                    Data.MemoChecklist.Insert(dataIdx + 1 + i, parsed[i]);
                }
            }
            else
            {
                Data.MemoChecklist.AddRange(parsed);
            }
        }
        else
        {
            Data.MemoChecklist.AddRange(parsed);
            _memoView.NewTodoInputBox.Clear();
        }

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        if (sourceVm == null)
        {
            _memoView.ScrollChecklistToEnd();
        }
        _manager.SaveContent();
    }

    private void OnDeleteChecklistItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MemoChecklistItemViewModel vm })
        {
            RemoveChecklistItem(vm);
        }
    }

    private void OnTogglePinChecklistItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MemoChecklistItemViewModel vm })
        {
            ToggleChecklistItemPin(vm);
        }
    }

    private void ToggleChecklistItemPin(MemoChecklistItemViewModel vm)
    {
        vm.IsPinned = !vm.IsPinned;
        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveContent();
    }

    private void OnCyclePriorityClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MemoChecklistItemViewModel vm })
        {
            vm.Priority = MemoHelper.CyclePriority(vm.Priority);
            TouchMemoUpdated();
            _manager.SaveContent();
        }
    }

    private void OnDueDatePillClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel vm } anchor)
        {
            ShowDueDateQuickMenu(vm, anchor);
        }
    }

    private void ShowDueDateQuickMenu(MemoChecklistItemViewModel vm, FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        PopulateDueDateMenuItems(menu.Items, vm);
        OpenScopedContextMenu(menu, anchor);
    }

    private void OnChecklistRowContextMenuRequested(MemoChecklistItemViewModel vm, FrameworkElement anchor)
    {
        var menu = new ContextMenu();

        var pinItem = new MenuItem { Header = vm.IsPinned ? "取消星标置顶" : "星标置顶" };
        pinItem.Click += (_, _) => ToggleChecklistItemPin(vm);
        menu.Items.Add(pinItem);

        var priorityMenu = new MenuItem { Header = "优先级" };
        foreach (var (label, level) in new[]
        {
            ("高优先级", MemoPriority.High),
            ("中优先级", MemoPriority.Medium),
            ("无优先级", MemoPriority.None)
        })
        {
            var pItem = new MenuItem { Header = label, IsChecked = vm.Priority == level };
            pItem.Click += (_, _) =>
            {
                vm.Priority = level;
                TouchMemoUpdated();
                _manager.SaveContent();
            };
            priorityMenu.Items.Add(pItem);
        }
        menu.Items.Add(priorityMenu);

        var dueMenu = new MenuItem { Header = "到期日期" };
        PopulateDueDateMenuItems(dueMenu.Items, vm);
        menu.Items.Add(dueMenu);

        var remindMenu = new MenuItem { Header = "到点提醒" };
        PopulateReminderMenuItems(remindMenu.Items, vm);
        menu.Items.Add(remindMenu);

        menu.Items.Add(new Separator());

        int visibleIdx = _memoChecklistRows.IndexOf(vm);
        if (visibleIdx > 0)
        {
            var moveUp = new MenuItem { Header = "上移一项" };
            moveUp.Click += (_, _) => MoveChecklistItemByOffset(vm, -1);
            menu.Items.Add(moveUp);
        }
        if (visibleIdx >= 0 && visibleIdx < _memoChecklistRows.Count - 1)
        {
            var moveDown = new MenuItem { Header = "下移一项" };
            moveDown.Click += (_, _) => MoveChecklistItemByOffset(vm, +1);
            menu.Items.Add(moveDown);
        }

        var copyItem = new MenuItem { Header = "复制此条内容" };
        copyItem.Click += (_, _) => TrySetClipboardText(vm.Text);
        menu.Items.Add(copyItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = "删除此条待办" };
        deleteItem.Click += (_, _) => RemoveChecklistItem(vm);
        menu.Items.Add(deleteItem);

        OpenScopedContextMenu(menu, anchor);
    }

    private void PopulateDueDateMenuItems(ItemCollection items, MemoChecklistItemViewModel vm)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        int daysUntilNextMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        if (daysUntilNextMonday == 0) daysUntilNextMonday = 7;

        (string Label, string Iso)[] presets =
        [
            ($"今天 ({today:M/d})", MemoHelper.FormatIsoDate(today)),
            ($"明天 ({today.AddDays(1):M/d})", MemoHelper.FormatIsoDate(today.AddDays(1))),
            ($"3 天后 ({today.AddDays(3):M/d})", MemoHelper.FormatIsoDate(today.AddDays(3))),
            ($"下周一 ({today.AddDays(daysUntilNextMonday):M/d})", MemoHelper.FormatIsoDate(today.AddDays(daysUntilNextMonday)))
        ];

        foreach (var (label, iso) in presets)
        {
            var mi = new MenuItem
            {
                Header = label,
                IsChecked = string.Equals(vm.DueDate, iso, StringComparison.Ordinal)
            };
            mi.Click += (_, _) => SetChecklistItemDueDate(vm, iso);
            items.Add(mi);
        }

        var customItem = new MenuItem { Header = "自定义日期…" };
        customItem.Click += (_, _) =>
        {
            var dlg = new InputDialog(
                "设置到期日期",
                "请输入日期（如 2026-12-05、12/05、今天、明天）：",
                vm.DueDate ?? MemoHelper.FormatIsoDate(today),
                owner: this);
            if (dlg.ShowDialog() != true) return;

            string input = dlg.InputText?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                SetChecklistItemDueDate(vm, null);
                return;
            }
            if (MemoHelper.TryParseUserDateInput(input, today, out string iso))
            {
                SetChecklistItemDueDate(vm, iso);
            }
            else
            {
                ConfirmDialog.ShowAlert("无法识别的日期格式，请输入类似 2026-12-05、12/05、今天 或 明天。", "日期格式提示");
            }
        };
        items.Add(customItem);

        if (!string.IsNullOrWhiteSpace(vm.DueDate))
        {
            items.Add(new Separator());
            var clearItem = new MenuItem { Header = "清除到期日期" };
            clearItem.Click += (_, _) => SetChecklistItemDueDate(vm, null);
            items.Add(clearItem);
        }
    }

    private void SetChecklistItemDueDate(MemoChecklistItemViewModel vm, string? isoDate)
    {
        vm.DueDate = isoDate;
        TouchMemoUpdated();
        _manager.SaveContent();
    }

    private void PopulateReminderMenuItems(ItemCollection items, MemoChecklistItemViewModel vm)
    {
        DateTime now = DateTime.Now;
        DateTime inOneHour = now.AddHours(1);
        DateTime tomorrowNine = now.Date.AddDays(1).AddHours(9);

        var oneHour = new MenuItem { Header = $"1 小时后 ({inOneHour:HH:mm})" };
        oneHour.Click += (_, _) => SetChecklistItemReminder(vm, inOneHour.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        items.Add(oneHour);

        var tomorrow = new MenuItem { Header = $"明早 09:00 ({tomorrowNine:M/d})" };
        tomorrow.Click += (_, _) => SetChecklistItemReminder(vm, tomorrowNine.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        items.Add(tomorrow);

        var custom = new MenuItem { Header = "自定义时间…" };
        custom.Click += (_, _) =>
        {
            string seed = vm.Model.ReminderAt ?? inOneHour.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var dlg = new InputDialog(
                "设置提醒时间",
                "请输入本地时间（如 2026-12-03 09:30 或 15:30）：",
                seed.Replace('T', ' '),
                owner: this);
            if (dlg.ShowDialog() != true) return;
            string input = dlg.InputText?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                SetChecklistItemReminder(vm, null);
                return;
            }
            if (TodoCommandService.TryParseReminderInput(input, now, out string? normalized))
            {
                SetChecklistItemReminder(vm, normalized);
            }
            else
            {
                ConfirmDialog.ShowAlert("无法识别的时间格式，请输入如 2026-12-03 09:30 或 15:30。", "提醒时间格式提示", owner: this);
            }
        };
        items.Add(custom);

        if (!string.IsNullOrWhiteSpace(vm.Model.ReminderAt))
        {
            items.Add(new Separator());
            var clear = new MenuItem { Header = "清除提醒" };
            clear.Click += (_, _) => SetChecklistItemReminder(vm, null);
            items.Add(clear);
        }
    }

    private void SetChecklistItemReminder(MemoChecklistItemViewModel vm, string? reminderAt)
    {
        vm.Model.ReminderAt = reminderAt;
        vm.Model.ReminderNotified = false;
        vm.RefreshDueDisplay();
        TouchMemoUpdated();
        _manager.SaveContent();
    }

    private void MoveChecklistItemByOffset(MemoChecklistItemViewModel vm, int delta)
    {
        var visibleModels = _memoChecklistRows.Select(r => r.Model).ToList();
        if (MemoHelper.MoveChecklistItemRelative(Data.MemoChecklist, visibleModels, vm.Model.Id, delta, Data.MemoAutoSortCompletedToBottom))
        {
            TouchMemoUpdated();
            RebuildMemoChecklistViewModels();
            _manager.SaveContent();
        }
    }

    private void OnChecklistItemReordered(string draggedId, string targetId)
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.Checklist) return;
        if (MemoHelper.ReorderChecklistItem(Data.MemoChecklist, draggedId, targetId, Data.MemoAutoSortCompletedToBottom))
        {
            TouchMemoUpdated();
            RebuildMemoChecklistViewModels();
            _manager.SaveContent();
        }
    }

    private void OpenScopedContextMenu(ContextMenu menu, FrameworkElement placementTarget)
    {
        menu.PlacementTarget = placementTarget;
        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            ApplyVisualStyle(animate: true);
        };
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ApplyVisualStyle(animate: true);
        };
        menu.IsOpen = true;
    }

    private void RemoveChecklistItem(MemoChecklistItemViewModel vm)
    {
        Data.MemoChecklist.Remove(vm.Model);
        _memoChecklistRows.Remove(vm);
        TouchMemoUpdated();
        UpdateMemoChecklistEmptyAndFooter();
        _manager.SaveContent();
    }

    private void OnNewTodoInputKeyDown(object sender, KeyEventArgs e)
    {
        if (_memoView == null) return;

        if (e.Key == Key.Up && string.IsNullOrEmpty(_memoView.NewTodoInputBox.Text) && _memoChecklistRows.Count > 0)
        {
            _memoView.FocusChecklistRow(_memoChecklistRows[^1], caretAtEnd: true);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter) return;
        string text = _memoView.NewTodoInputBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        var model = new MemoChecklistItem { Text = text, IsCompleted = false };
        Data.MemoChecklist.Add(model);
        _memoView.NewTodoInputBox.Clear();
        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _memoView.ScrollChecklistToEnd();
        _manager.SaveContent();
        e.Handled = true;
    }

    private void OnToggleHideCompletedClick(object sender, RoutedEventArgs e)
    {
        if (Data.Kind != FenceKind.Memo) return;
        Data.MemoHideCompleted = !Data.MemoHideCompleted;
        RebuildMemoChecklistViewModels();
        _manager.SaveContent();
    }

    private void SetAllChecklistCompleted(bool completed)
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoChecklist.Count == 0) return;
        bool changed = false;
        foreach (var item in Data.MemoChecklist)
        {
            if (item.IsCompleted != completed)
            {
                item.IsCompleted = completed;
                changed = true;
            }
        }
        if (!changed) return;

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveContent();
    }

    private void ClearCompletedChecklistItems()
    {
        int removed = Data.MemoChecklist.RemoveAll(i => i.IsCompleted);
        if (removed == 0) return;

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveContent();
    }

    private void OnClearCompletedTodosClick(object sender, RoutedEventArgs e) => ClearCompletedChecklistItems();

    private void AppendDroppedContentToMemo(string content)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null || string.IsNullOrWhiteSpace(content))
            return;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            var items = MemoHelper.SplitLinesToChecklistItems(content);
            if (items.Count == 0) return;
            Data.MemoChecklist.AddRange(items);
            TouchMemoUpdated();
            RebuildMemoChecklistViewModels();
            _memoView.ScrollChecklistToEnd();
            _manager.SaveContent();
            PlayMicroBounce(1.016, 220);
            PlayBadgeTwinkle();
            return;
        }

        string existing = Data.MemoText ?? string.Empty;
        string trimmedNew = content.Trim('\r', '\n');
        string combined = string.IsNullOrWhiteSpace(existing)
            ? trimmedNew
            : existing.TrimEnd('\r', '\n') + Environment.NewLine + trimmedNew;

        Data.MemoText = combined;
        _suppressMemoSync = true;
        try
        {
            _memoView.MemoEditorBox.Text = combined;
            UpdateMemoPlaceholderVisibility();
        }
        finally
        {
            _suppressMemoSync = false;
        }
        TouchMemoUpdated();
        _manager.SaveContent();
        PlayMicroBounce(1.016, 220);
        PlayBadgeTwinkle();
    }

    private void RefreshMemoAttachments()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        Data.MemoAttachments ??= [];
        _memoAttachmentRows.Clear();

        string configDir = _manager.Storage.ConfigDirectory;
        foreach (var att in Data.MemoAttachments)
        {
            string? fullPath = MemoAttachmentService.GetAttachmentFullPath(configDir, Data.Id, att.FileName);
            if (fullPath == null || !File.Exists(fullPath))
                continue;

            var row = new MemoAttachmentViewModel
            {
                Model = att,
                FullPath = fullPath
            };
            _memoAttachmentRows.Add(row);

            _ = MemoAttachmentService.LoadThumbnailAsync(fullPath).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result != null && !_allowClose)
                {
                    Dispatcher.BeginInvoke(() => row.Thumbnail = t.Result);
                }
            }, TaskScheduler.Default);
        }

        _memoView.MemoAttachmentsBorder.Visibility = _memoAttachmentRows.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AddMemoImageAttachments(IEnumerable<MemoAttachment> added)
    {
        var list = added.ToList();
        if (list.Count == 0) return;

        Data.MemoAttachments ??= [];
        Data.MemoAttachments.AddRange(list);
        TouchMemoUpdated();
        RefreshMemoAttachments();
        _manager.SaveContent();
        PlayMicroBounce(1.014, 200);
        PlayBadgeTwinkle();
    }

    private async void OnMemoClipboardImagePasteRequested()
    {
        try
        {
            if (Data.Kind != FenceKind.Memo || _allowClose) return;

            IDataObject? dataObj = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    dataObj = Clipboard.GetDataObject();
                    break;
                }
                catch (ExternalException)
                {
                    if (attempt < 3)
                        await Task.Delay(20);
                }
            }
            if (dataObj == null || _allowClose) return;

            var (added, errorMsg) = MemoAttachmentService.TrySaveFromClipboard(
                dataObj, _manager.Storage.ConfigDirectory, Data.Id);
            if (added.Count > 0)
            {
                AddMemoImageAttachments(added);
            }
            else if (!string.IsNullOrWhiteSpace(errorMsg))
            {
                ConfirmDialog.ShowAlert(errorMsg, "贴图提示", owner: this);
            }
        }
        catch
        {
            // 防止剪贴板或异步粘贴回调异常导致未捕获异常
        }
    }

    private void OnMemoPickAttachmentImageRequested()
    {
        if (Data.Kind != FenceKind.Memo || _allowClose) return;

        var dlg = new OpenFileDialog
        {
            Title = "选择要贴入备忘录的图片（仅创建副本，不改动原图）",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0)
            return;

        var (added, skipped) = MemoAttachmentService.SaveImageFiles(
            _manager.Storage.ConfigDirectory, Data.Id, dlg.FileNames);
        if (added.Count > 0)
        {
            AddMemoImageAttachments(added);
        }
        if (skipped.Count > 0)
        {
            ConfirmDialog.ShowAlert($"以下图片超过 10 MB 限制或无法读取，已跳过：{string.Join("、", skipped)}", "贴图提示", owner: this);
        }
    }

    private void OnMemoAttachmentThumbnailClicked(object? raw)
    {
        if (raw is MemoAttachmentViewModel vm && File.Exists(vm.FullPath))
        {
            Win32Interop.OpenWithShell(vm.FullPath);
        }
    }

    private void OnMemoDeleteAttachmentClicked(object? raw)
    {
        if (raw is not MemoAttachmentViewModel vm) return;

        Data.MemoAttachments?.RemoveAll(a => string.Equals(a.Id, vm.Model.Id, StringComparison.Ordinal));
        MemoAttachmentService.DeleteAttachment(_manager.Storage.ConfigDirectory, Data.Id, vm.Model.FileName);
        TouchMemoUpdated();
        RefreshMemoAttachments();
        _manager.SaveContent();
    }
}
