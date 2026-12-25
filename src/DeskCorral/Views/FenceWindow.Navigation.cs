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
    /// <summary>
    /// 子组以内嵌分区展示，不再“进入”子组：沿路径展开所有分区并滚动到最内层分区标题。
    /// </summary>
    public void NavigateToGroupPath(IReadOnlyList<string>? groupPathIds)
    {
        if (Data.Kind != FenceKind.Custom) return;

        if (_itemsView?.IsSearchBarVisible == true)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        _currentGroupPathIds.Clear();
        var (_, chain) = FenceItemHelper.ResolveGroupPath(Data.Items, groupPathIds);
        bool expandedAny = false;
        foreach (var group in chain)
        {
            if (group.IsCollapsed)
            {
                group.IsCollapsed = false;
                expandedAny = true;
            }
        }

        RefreshItems(recheckMissingTargets: false);
        if (expandedAny) _manager.SaveContent();
        if (chain.Count > 0) ScrollSectionIntoView(chain[^1].Id);
    }

    private void ScrollSectionIntoView(string groupId)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_itemsView == null) return;
            int idx = _tileRows.FindIndex(r => r.Kind == FenceLayoutRowKind.SectionHeader &&
                                               string.Equals(r.Group?.Id, groupId, StringComparison.Ordinal));
            if (idx >= 0) _itemsView.ScrollRowIntoView(idx);
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>折叠 / 展开一个内嵌分区（状态写入配置）。</summary>
    private void ToggleSectionCollapsed(FenceItem group)
    {
        if (Data.Kind != FenceKind.Custom || !group.IsGroup) return;
        group.IsCollapsed = !group.IsCollapsed;
        ClearSelection();
        RefreshItems(recheckMissingTargets: false);
        _manager.SaveContent();
    }

    private (List<FenceItem> CurrentList, List<FenceItem> BreadcrumbChain) ResolveCurrentCustomLevel()
    {
        var (currentList, chain) = FenceItemHelper.ResolveGroupPath(Data.Items, _currentGroupPathIds);
        if (chain.Count != _currentGroupPathIds.Count)
        {
            _currentGroupPathIds.Clear();
            foreach (var g in chain)
            {
                _currentGroupPathIds.Add(g.Id);
            }
        }
        return (currentList, chain);
    }

    private string CurrentPortalDirectory =>
        Data.Kind == FenceKind.FolderPortal
            ? _portalNav.GetCurrentDirectory(Data.PortalPath)
            : (Data.PortalPath ?? string.Empty);

    private void SyncBreadcrumbUi(List<FenceItem> breadcrumbChain, int currentItemCount)
    {
        if (_itemsView == null || Data.Kind != FenceKind.Custom) return;
        var titles = breadcrumbChain.Select(g => g.DisplayName).ToList();
        bool canNest = breadcrumbChain.Count < FenceItemHelper.MaxGroupDepth;
        _itemsView.UpdateBreadcrumbs(Data.Title, titles, currentItemCount, canNest);
    }

    private void SyncPortalBreadcrumbUi(int currentItemCount)
    {
        if (_itemsView == null || Data.Kind != FenceKind.FolderPortal) return;
        var titles = _portalNav.GetTitles();
        _itemsView.UpdateBreadcrumbs(Data.Title, titles, currentItemCount, canCreateNestedGroup: false);
    }

    private void EnterPortalSubfolder(string displayName, string targetDirectoryPath)
    {
        if (Data.Kind != FenceKind.FolderPortal) return;
        _ = CurrentPortalDirectory;
        if (!_portalNav.TryEnter(displayName, targetDirectoryPath))
            return;

        if ((_itemsView?.IsSearchBarVisible == true || !string.IsNullOrWhiteSpace(_activeSearchQuery)) && _itemsView != null)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        ClearSelection();
        SetupPortalWatcher();
        UpdateHeaderMetadata();
        RefreshItems(recheckMissingTargets: false);
        PlaySubGroupTransition(entering: true);
    }

    private void EnterSubGroup(FenceItem group)
    {
        if (Data.Kind != FenceKind.Custom || !group.IsGroup) return;
        var located = FenceItemHelper.FindItemLocation(Data.Items, group.Id);
        if (located == null || !located.Value.Item.IsGroup) return;

        var path = located.Value.AncestorChain.Select(a => a.Id).Append(group.Id).ToList();
        NavigateToGroupPath(path);
    }

    private void NavigateUpOneLevel()
    {
        if (Data.Kind == FenceKind.FolderPortal)
        {
            if (!_portalNav.TryNavigateUp()) return;
            if (_itemsView?.IsSearchBarVisible == true)
            {
                _itemsView.SetSearchBarVisible(false, focus: false);
                _activeSearchQuery = string.Empty;
            }
            ClearSelection();
            SetupPortalWatcher();
            UpdateHeaderMetadata();
            RefreshItems(recheckMissingTargets: false);
            PlaySubGroupTransition(entering: false);
            return;
        }

        if (Data.Kind != FenceKind.Custom || _currentGroupPathIds.Count == 0) return;

        if (_itemsView?.IsSearchBarVisible == true)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        _currentGroupPathIds.RemoveAt(_currentGroupPathIds.Count - 1);
        ClearSelection();
        RefreshItems(recheckMissingTargets: false);
        PlaySubGroupTransition(entering: false);
    }

    private void NavigateToBreadcrumbLevel(int level)
    {
        if (Data.Kind == FenceKind.FolderPortal)
        {
            if (!_portalNav.TryNavigateToLevel(level)) return;
            if (_itemsView?.IsSearchBarVisible == true)
            {
                _itemsView.SetSearchBarVisible(false, focus: false);
                _activeSearchQuery = string.Empty;
            }
            ClearSelection();
            SetupPortalWatcher();
            UpdateHeaderMetadata();
            RefreshItems(recheckMissingTargets: false);
            PlaySubGroupTransition(entering: false);
            return;
        }

        if (Data.Kind != FenceKind.Custom) return;
        int clamped = Math.Clamp(level, 0, _currentGroupPathIds.Count);
        if (clamped == _currentGroupPathIds.Count) return;

        if (_itemsView?.IsSearchBarVisible == true)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        _currentGroupPathIds.RemoveRange(clamped, _currentGroupPathIds.Count - clamped);
        ClearSelection();
        RefreshItems(recheckMissingTargets: false);
        PlaySubGroupTransition(entering: false);
    }

    private void PlaySubGroupTransition(bool entering)
    {
        if (_itemsView?.ItemsViewportHost == null) return;
        int renderTier = GetCurrentRenderTier();
        if (!RenderPerformancePolicy.ShouldAnimateHoverTransition(renderTier)) return;

        var host = _itemsView.ItemsViewportHost;
        int fps = GetTargetAnimationFps();
        var dur = TimeSpan.FromMilliseconds(130);

        host.BeginAnimation(OpacityProperty, null);
        AnimateDouble(host, OpacityProperty, 0.42, 1.0, dur, EaseOutCubic, desiredFrameRate: fps);

        if (host.RenderTransform is not TranslateTransform tt || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            host.RenderTransform = tt;
        }
        double fromX = entering ? 8.0 : -8.0;
        tt.BeginAnimation(TranslateTransform.XProperty, null);
        AnimateDouble(tt, TranslateTransform.XProperty, fromX, 0.0, dur, EaseOutCubic, desiredFrameRate: fps);
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1 &&
            ((Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0) ||
             (Data.Kind == FenceKind.FolderPortal && _portalNav.IsInSubfolder)))
        {
            NavigateUpOneLevel();
            e.Handled = true;
            return;
        }

        // 鼠标中键点击传送门内子文件夹或快捷方式时，直接用系统资源管理器在新窗口打开
        if (e.ChangedButton == MouseButton.Middle &&
            Data.Kind == FenceKind.FolderPortal &&
            _itemsView != null)
        {
            var hit = HitTestTileAtPoint(e.GetPosition(_itemsView));
            if (hit != null && !string.IsNullOrWhiteSpace(hit.Model.TargetPath))
            {
                try
                {
                    Win32Interop.OpenWithShell(hit.Model.TargetPath);
                    e.Handled = true;
                }
                catch
                {
                    // ignore
                }
            }
        }
    }
}
