using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DeskCorral.Models;
using DeskCorral.Services;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DeskCorral.Tests;

/// <summary>
/// 把围栏的拖放数据直接交给 Windows 外壳的 IDropTarget，不移动鼠标。
/// 只在临时目录里真正放下；桌面和回收站只询问允许的效果。
/// </summary>
public sealed class FenceItemDragTests : IDisposable
{
    private const string DesktopFolder = "shell:Desktop";
    private const string RecycleBinFolder = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    private const int LeftButton = 0x1;
    private const int LeftButtonWithShift = 0x5; // 按住 Shift 会要求资源管理器移动文件
    private const string Content = "原文件内容";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralItemDragTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _sourceDir;
    private readonly string _targetDir;
    private readonly FenceItem _item;

    public FenceItemDragTests()
    {
        _sourceDir = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
        _targetDir = Directory.CreateDirectory(Path.Combine(_tempDir, "target")).FullName;
        _item = new FenceItem { Id = "item", TargetPath = Path.Combine(_sourceDir, "虚构计划.txt") };
        File.WriteAllText(_item.TargetPath, Content);
    }

    [Theory]
    [InlineData(FenceKind.Custom, LeftButton)]
    [InlineData(FenceKind.Custom, LeftButtonWithShift)]
    [InlineData(FenceKind.FolderPortal, LeftButton)]
    [InlineData(FenceKind.FolderPortal, LeftButtonWithShift)]
    public void DropOnExplorerFolder_NeverMovesOriginal(FenceKind kind, int keys) => RunOnStaThread(() =>
    {
        var effect = DragTo(_targetDir, kind, keys, drop: true);

        Assert.False(effect.HasFlag(DragDropEffects.Move));
        if (effect == DragDropEffects.Copy)
            WaitUntil(() => IsFullyCopied(Path.Combine(_targetDir, "虚构计划.txt")));
        Assert.Equal(Content, File.ReadAllText(_item.TargetPath));
    });

    [Fact]
    public void DropOnExplorerFolder_Copies() => RunOnStaThread(() =>
        Assert.Equal(DragDropEffects.Copy, DragTo(_targetDir, FenceKind.Custom, LeftButton, drop: false)));

    [Theory]
    [InlineData(DesktopFolder, LeftButton)]
    [InlineData(DesktopFolder, LeftButtonWithShift)]
    [InlineData(RecycleBinFolder, LeftButtonWithShift)]
    public void HoverDesktopOrRecycleBin_DoesNotOfferMove(string shellFolder, int keys) => RunOnStaThread(() =>
        Assert.False(DragTo(shellFolder, FenceKind.Custom, keys, drop: false).HasFlag(DragDropEffects.Move)));

    [Fact]
    public void RecycleBin_RejectsDrop() => RunOnStaThread(() =>
        Assert.Equal(DragDropEffects.None, DragTo(RecycleBinFolder, FenceKind.Custom, LeftButton, drop: false)));

    [Fact]
    public void CreateData_CustomFence_CarriesReferenceForInternalMove() => RunOnStaThread(() =>
    {
        var fence = new FenceData { Id = "fence", Kind = FenceKind.Custom };
        var group = new FenceItem { Id = "group", Kind = FenceItemKind.Group };

        var itemData = FenceItemDrag.CreateData(fence, _item)!;
        var groupData = FenceItemDrag.CreateData(fence, group)!;

        Assert.Equal("fence|item", itemData.GetData(FenceItemDrag.InternalFormat));
        Assert.Equal("fence|group", groupData.GetData(FenceItemDrag.InternalFormat));
        Assert.False(groupData.GetDataPresent(DataFormats.FileDrop));
    });

    [Fact]
    public void CreateData_FolderPortal_CarriesOnlyExistingFile() => RunOnStaThread(() =>
    {
        var portal = new FenceData { Kind = FenceKind.FolderPortal };
        var missing = new FenceItem { TargetPath = Path.Combine(_sourceDir, "不存在.txt") };

        Assert.False(FenceItemDrag.CreateData(portal, _item)!.GetDataPresent(FenceItemDrag.InternalFormat));
        Assert.Null(FenceItemDrag.CreateData(portal, missing));
    });

    /// <summary>外壳复制完后可能还会短暂占用文件，清理时重试。</summary>
    public void Dispose() => Assert.True(SpinWait.SpinUntil(TryDeleteTempDir, TimeSpan.FromSeconds(5)), "临时目录清理失败");

    private bool TryDeleteTempDir()
    {
        try { Directory.Delete(_tempDir, recursive: true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private DragDropEffects DragTo(string shellPath, FenceKind kind, int keys, bool drop)
    {
        var data = FenceItemDrag.CreateData(new FenceData { Kind = kind }, _item)!;
        var target = GetShellDropTarget(shellPath);
        int allowed = (int)FenceItemDrag.AllowedEffects;

        int effect = allowed;
        target.DragEnter(data, keys, 0, ref effect);
        if (!drop || effect == 0)
        {
            target.DragLeave();
            return (DragDropEffects)effect;
        }

        effect = allowed;
        target.Drop(data, keys, 0, ref effect);
        return (DragDropEffects)effect;
    }

    private static bool IsFullyCopied(string path)
    {
        try { return File.ReadAllText(path) == Content; }
        catch (IOException) { return false; }
    }

    /// <summary>外壳在后台线程复制，等待时要继续处理本线程的 COM 消息。</summary>
    private static void WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "等待资源管理器复制超时");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(20);
        }
    }

    private static void RunOnStaThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
            try { test(); }
            catch (Exception ex) { failure = ex; }
            finally { OleUninitialize(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "外壳没有响应，可能弹出了对话框");
        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    private static IDropTarget GetShellDropTarget(string shellPath)
    {
        Guid shellItemId = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref shellItemId, out var shellItem);
        Guid uiObjectHandler = new("3981E225-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFUIObject
        Guid dropTargetId = typeof(IDropTarget).GUID;
        shellItem.BindToHandler(IntPtr.Zero, ref uiObjectHandler, ref dropTargetId, out var target);
        return (IDropTarget)target;
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid interfaceId, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object handler);
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        void DragEnter(ComDataObject data, int keyState, long point, ref int effect);
        void DragOver(int keyState, long point, ref int effect);
        void DragLeave();
        void Drop(ComDataObject data, int keyState, long point, ref int effect);
    }
}
