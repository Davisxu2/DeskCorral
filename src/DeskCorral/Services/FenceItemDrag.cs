using System.IO;
using System.Windows;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 从围栏拖出条目时携带的数据与允许的效果。
/// </summary>
public static class FenceItemDrag
{
    /// <summary>围栏之间识别条目的私有格式，内容为“围栏 Id|条目 Id”。</summary>
    public const string InternalFormat = "DeskCorral.ItemMove";

    /// <summary>
    /// 只允许复制：资源管理器、桌面和回收站因此都不能移动或删除原文件。
    /// 围栏内重排和跨围栏移动只改引用，拖放目标也必须返回此效果，否则系统会拒绝放下。
    /// </summary>
    public const DragDropEffects AllowedEffects = DragDropEffects.Copy;

    /// <summary>没有可拖出的内容时返回 null。</summary>
    public static DataObject? CreateData(FenceData fence, FenceItem item)
    {
        bool hasFile = !item.IsGroup && (File.Exists(item.TargetPath) || Directory.Exists(item.TargetPath));
        if (!hasFile && fence.Kind != FenceKind.Custom)
            return null;

        var data = new DataObject();
        if (hasFile)
            data.SetFileDropList([item.TargetPath]);
        if (fence.Kind == FenceKind.Custom)
            data.SetData(InternalFormat, $"{fence.Id}|{item.Id}");
        return data;
    }
}
