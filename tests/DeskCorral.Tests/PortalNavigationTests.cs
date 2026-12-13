using System.IO;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class PortalNavigationTests
{
    [Fact]
    public void PortalNavigation_SupportsMultiLevelEnterBreadcrumbJumpUpAndReset()
    {
        var nav = new PortalNavigationState();
        string root = @"D:\WorkDocs";
        string subA = @"D:\WorkDocs\Q4";
        string subB = @"D:\WorkDocs\Q4\Contracts";

        var existingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root, subA, subB };
        bool Exists(string path) => existingDirs.Contains(path);

        Assert.Equal(root, nav.GetCurrentDirectory(root));
        Assert.False(nav.IsInSubfolder);

        Assert.True(nav.TryEnter("Q4", subA, Exists));
        Assert.True(nav.TryEnter("Contracts", subB, Exists));
        Assert.True(nav.IsInSubfolder);
        Assert.Equal(2, nav.Depth);
        Assert.Equal(["Q4", "Contracts"], nav.GetTitles());
        Assert.Equal(subB, nav.GetCurrentDirectory(root));

        // 防止同路径或祖先环重复压栈
        Assert.False(nav.TryEnter("Q4", subA, Exists));
        Assert.False(nav.TryEnter("Root", root, Exists));

        // 回到第 1 级面包屑
        Assert.True(nav.TryNavigateToLevel(1));
        Assert.Equal(subA, nav.GetCurrentDirectory(root));
        Assert.Equal(["Q4"], nav.GetTitles());

        // 再返回根目录
        Assert.True(nav.TryNavigateUp());
        Assert.False(nav.IsInSubfolder);
        Assert.Equal(root, nav.GetCurrentDirectory(root));
    }

    [Fact]
    public void PortalNavigation_EnforcesMaxDepthAndReconcilesDeletedSubfolder()
    {
        var nav = new PortalNavigationState();
        string root = @"D:\Root";
        var existingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };

        nav.Reset(root);
        for (int i = 1; i <= PortalNavigationState.MaxDepth + 3; i++)
        {
            string next = $@"D:\Root\L{i}";
            existingDirs.Add(next);
            bool entered = nav.TryEnter($"L{i}", next, existingDirs.Contains);
            if (i <= PortalNavigationState.MaxDepth)
                Assert.True(entered);
            else
                Assert.False(entered);
        }
        Assert.Equal(PortalNavigationState.MaxDepth, nav.Depth);

        // 模拟 L10..L16 被外部删除，自动回退至 L9
        for (int i = 10; i <= PortalNavigationState.MaxDepth; i++)
        {
            existingDirs.Remove($@"D:\Root\L{i}");
        }

        Assert.True(nav.ReconcileExistingDirectory(existingDirs.Contains));
        Assert.Equal(9, nav.Depth);
        Assert.Equal(@"D:\Root\L9", nav.GetCurrentDirectory(root));
        Assert.False(nav.ReconcileExistingDirectory(existingDirs.Contains));
    }
}
