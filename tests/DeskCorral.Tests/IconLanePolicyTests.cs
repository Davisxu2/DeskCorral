using DeskCorral.Native;

namespace DeskCorral.Tests;

public sealed class IconLanePolicyTests
{
    [Theory]
    [InlineData(@"C:\a\Report.DOCX", false, ".docx")]
    [InlineData(@"C:\a\README", false, "<none>")]
    [InlineData(@"C:\a\folder.v2", true, "<dir>")]
    public void GetTypeKey_NormalizesExtension(string path, bool isDir, string expected)
    {
        Assert.Equal(expected, IconLanePolicy.GetTypeKey(path, isDir));
    }

    [Theory]
    [InlineData(@"C:\a\app.exe", false, true)]
    [InlineData(@"C:\a\Shortcut.LNK", false, true)]
    [InlineData(@"C:\a\site.url", false, true)]
    [InlineData(@"C:\a\logo.ico", false, true)]
    [InlineData(@"C:\a\notes.txt", false, false)]
    [InlineData(@"C:\a\app.exe", true, false)]
    public void RequiresRealIcon_OnlyForPerFileIconTypes(string path, bool isDir, bool expected)
    {
        Assert.Equal(expected, IconLanePolicy.RequiresRealIcon(path, isDir));
    }

    [Theory]
    [InlineData(@"C:\p\photo.JPG", false, true)]
    [InlineData(@"C:\p\clip.mp4", false, true)]
    [InlineData(@"C:\p\doc.pdf", false, true)]
    [InlineData(@"C:\p\doc.docx", false, false)]
    [InlineData(@"C:\p\photos.png", true, false)]
    public void IsThumbnailCandidate_ImagesVideosPdf(string path, bool isDir, bool expected)
    {
        Assert.Equal(expected, IconLanePolicy.IsThumbnailCandidate(path, isDir));
    }

    [Theory]
    [InlineData(@"\\NAS\Share\docs\a.txt", @"\\nas\share")]
    [InlineData(@"//nas/share/a.txt", @"\\nas\share")]
    [InlineData(@"\\nas", @"\\nas")]
    [InlineData(@"Z:\work\a.txt", "z:")]
    [InlineData("relative.txt", null)]
    public void GetNetworkRootKey_GroupsByShareOrDrive(string path, string? expected)
    {
        Assert.Equal(expected, IconLanePolicy.GetNetworkRootKey(path));
    }

    [Fact]
    public void GetRealLanePriority_ExeFirstNetworkLast()
    {
        Assert.Equal(0, IconLanePolicy.GetRealLanePriority(@"C:\a.exe", false, isNetwork: false));
        Assert.Equal(1, IconLanePolicy.GetRealLanePriority(@"C:\a.txt", false, isNetwork: false));
        Assert.Equal(2, IconLanePolicy.GetRealLanePriority(@"\\nas\s\a.exe", false, isNetwork: true));
    }

    [Fact]
    public void NetworkPathBlacklist_BlocksSlowRootForDurationThenExpires()
    {
        var list = new NetworkPathBlacklist(slowThresholdMs: 1500, blacklistDurationMs: 300_000);

        Assert.False(list.ReportDuration(@"\nas\share", elapsedMs: 1200, nowMs: 0));
        Assert.False(list.IsBlocked(@"\nas\share", nowMs: 10));

        Assert.True(list.ReportDuration(@"\nas\share", elapsedMs: 1600, nowMs: 1000));
        Assert.True(list.IsBlocked(@"\NAS\Share", nowMs: 1000 + 299_999));
        Assert.False(list.IsBlocked(@"\nas\share", nowMs: 1000 + 300_000));
        Assert.False(list.IsBlocked(@"\other\share", nowMs: 2000));
    }
}
