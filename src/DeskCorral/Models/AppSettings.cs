namespace DeskCorral.Models;

/// <summary>
/// 围栏背景材质与动态模糊模式
/// </summary>
public enum FenceBackdropMode
{
    /// <summary>始终保持 Windows 11 亚克力毛玻璃</summary>
    AlwaysAcrylic,

    /// <summary>静默时完全透明，鼠标悬停或选中时平滑切换为高斯模糊</summary>
    TransparentToBlurOnHover,

    /// <summary>静默与经过时完全透明，仅点击/选中围栏时启用高斯模糊</summary>
    TransparentToBlurOnSelect,

    /// <summary>纯色半透明背景（不使用毛玻璃/模糊）</summary>
    SolidTranslucent,

    /// <summary>始终保持轻量级 DWM 高斯模糊（低 GPU 占用，核显/高刷屏/动态壁纸流畅推荐）</summary>
    AlwaysGaussianBlur
}

/// <summary>
/// 性能模式偏好
/// </summary>
public enum PerformanceModePreference
{
    /// <summary>自动：WPF 渲染层级 &lt; 2（软件/部分加速）或远程桌面会话时自动开启</summary>
    Auto = 0,

    /// <summary>始终开启：纯色半透明材质 + 关闭非必要动效</summary>
    On = 1,

    /// <summary>始终关闭</summary>
    Off = 2
}

/// <summary>
/// 应用全局配置与持久化根对象
/// </summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// 双击桌面空白处隐藏/显示所有围栏
    /// </summary>
    public bool EnableDoubleClickQuickHide { get; set; } = true;

    /// <summary>
    /// 双击桌面空白处 Quick-Hide 时，是否同时隐藏/显示 Windows 系统原生桌面图标
    /// </summary>
    public bool QuickHideIncludesDesktopIcons { get; set; } = true;

    /// <summary>
    /// 运行 DeskCorral 时是否自动隐藏 Windows 系统原生桌面图标（退出时自动恢复）
    /// </summary>
    public bool HideNativeDesktopIconsWhileRunning { get; set; }

    /// <summary>
    /// 是否在 Windows 桌面右键菜单中添加“配置 DeskCorral”入口
    /// </summary>
    public bool EnableDesktopContextMenu { get; set; } = true;

    /// <summary>
    /// 拖动/缩放围栏时自动对齐网格与其他围栏边缘
    /// </summary>
    public bool EnableSnapToGrid { get; set; } = true;

    /// <summary>
    /// 调整某个围栏大小时，相邻围栏自动跟着缩小或贴边让位
    /// </summary>
    public bool EnableCooperativeResize { get; set; } = true;

    /// <summary>
    /// 自动排布与联动缩放时的围栏间距（像素）
    /// </summary>
    public int LayoutGap { get; set; } = 12;

    /// <summary>
    /// 对齐网格步长（像素）
    /// </summary>
    public int GridSize { get; set; } = 16;

    /// <summary>
    /// 围栏背景材质与动态模糊模式
    /// </summary>
    public FenceBackdropMode BackdropMode { get; set; } = FenceBackdropMode.AlwaysAcrylic;

    /// <summary>
    /// 新建围栏默认底色（Hex）；未设置时跟随经典深海蓝或用户在设置中选定的全局主题
    /// </summary>
    public string? DefaultTintColor { get; set; }

    /// <summary>
    /// 新建围栏默认标题栏色调（Hex）
    /// </summary>
    public string? DefaultHeaderColor { get; set; }

    /// <summary>
    /// 新建围栏默认背景不透明度（0.10 ~ 1.00，1.00 为实色）
    /// </summary>
    public double? DefaultBackgroundOpacity { get; set; }

    /// <summary>
    /// 兼容旧配置字段：是否启用亚克力背景
    /// </summary>
    public bool EnableAcrylicBackdrop { get; set; } = true;

    /// <summary>
    /// 是否开机自启动
    /// </summary>
    public bool StartWithWindows { get; set; }

    /// <summary>
    /// 是否自动监听桌面新增文件并按规则归类到对应围栏
    /// </summary>
    public bool AutoWatchDesktopForRules { get; set; }

    /// <summary>
    /// 是否允许 AI 助手（MCP）提交并执行围栏整理计划、修改整理偏好
    /// </summary>
    public bool AllowAiOrganize { get; set; } = true;

    /// <summary>
    /// 执行或撤销 AI 整理、更新整理偏好前是否弹窗由用户确认
    /// </summary>
    public bool AiOrganizeRequireConfirm { get; set; } = true;

    /// <summary>
    /// 用户的围栏整理偏好说明（AI 整理前读取；规则写不出来的判断，例如“按项目分”“某围栏别动”）
    /// </summary>
    public string AiOrganizePreferences { get; set; } = string.Empty;

    /// <summary>
    /// 当前是否处于 Quick-Hide 隐藏状态
    /// </summary>
    public bool AreFencesHidden { get; set; }

    /// <summary>
    /// 全局锁定所有围栏位置和大小
    /// </summary>
    public bool LockAllFences { get; set; }

    /// <summary>
    /// 是否启用全局 Peek 呼出热键（将围栏临时置顶到所有应用窗口之上）
    /// </summary>
    public bool EnablePeekHotkey { get; set; } = true;

    /// <summary>
    /// 全局 Peek 快捷键组合（如 "Win+Shift+F" / "Alt+Space" / "Ctrl+Alt+Space"）
    /// </summary>
    public string PeekHotkey { get; set; } = "Win+Shift+F";

    /// <summary>
    /// 是否启用全局跨围栏快搜快捷键（Spotlight 风格浮层搜索所有围栏、传送门与备忘录）
    /// </summary>
    public bool EnableQuickSearchHotkey { get; set; } = true;

    /// <summary>
    /// 全局跨围栏快搜快捷键组合（默认 "Ctrl+Shift+Space"）
    /// </summary>
    public string QuickSearchHotkey { get; set; } = "Ctrl+Shift+Space";

    /// <summary>
    /// 隐私遮罩模式：投屏、开会或离席时自动遮蔽围栏内图标、文件名与备忘录内容
    /// </summary>
    public bool PrivacyModeEnabled { get; set; }

    /// <summary>
    /// 隐私遮罩开启时，鼠标悬停到围栏上方是否临时显示内容（移开自动重新遮蔽）
    /// </summary>
    public bool PrivacyRevealOnHover { get; set; } = true;

    /// <summary>
    /// 是否支持单击围栏内图标直接打开（关闭则保持 Windows 默认双击打开习惯）
    /// </summary>
    public bool SingleClickToOpen { get; set; }

    /// <summary>
    /// 显示器增减或分辨率切换时自动按显示拓扑保存/恢复围栏布局，并防止越界丢失
    /// </summary>
    public bool AutoAdaptDisplayChanges { get; set; } = true;

    /// <summary>
    /// 性能模式偏好：自动（低配/远程桌面自动开启）、强制开启或强制关闭。
    /// 性能模式只改变生效材质与动效，绝不改写用户保存的 <see cref="BackdropMode"/>。
    /// </summary>
    public PerformanceModePreference PerformanceModePreference { get; set; } = PerformanceModePreference.Auto;

    /// <summary>
    /// 是否已提示过“已为当前设备自动开启性能模式”（仅提示一次）
    /// </summary>
    public bool PerformanceNoticeShown { get; set; }

    /// <summary>
    /// 是否允许在桌面空白处按住鼠标右键拖出矩形来新建围栏
    /// </summary>
    public bool EnableRightDragCreateFence { get; set; } = true;

    /// <summary>
    /// 已提示过冲突的热键标识（如 "Peek:Win+Shift+F"），同一组合只气泡提示一次
    /// </summary>
    public List<string> HotkeyConflictNotifiedFor { get; set; } = [];

    /// <summary>
    /// 是否为本地图片/视频/PDF 等显示缩略图（网络路径始终使用类型图标）
    /// </summary>
    public bool ShowThumbnails { get; set; } = true;

    /// <summary>
    /// 是否允许拖动围栏到屏幕左/右/上边缘自动贴边收起为抽屉条
    /// </summary>
    public bool EnableEdgeDocking { get; set; } = true;

    /// <summary>
    /// 是否每日自动将配置与备忘录贴图打包备份到「文档\DeskCorral\Backups」（保留最近 7 份）
    /// </summary>
    public bool EnableAutoBackup { get; set; } = true;

    /// <summary>
    /// 是否已完成首次启动自动归类引导（老版本升级时自动标记为 true）
    /// </summary>
    public bool OnboardingCompleted { get; set; }

    /// <summary>
    /// 桌面打字小猫配置
    /// </summary>
    public PetSettings Pet { get; set; } = new();

    /// <summary>
    /// 超轻量“随手译”配置（默认关闭）
    /// </summary>
    public TranslationSettings Translation { get; set; } = new();

    /// <summary>
    /// Google 日历同步（日程围栏）配置；不含任何令牌或密钥
    /// </summary>
    public GoogleCalendarSettings GoogleCalendar { get; set; } = new();

    /// <summary>
    /// 待办同步使用的网盘文件夹；null 表示没有开启同步
    /// </summary>
    public string? TodoSyncFolder { get; set; }

    /// <summary>
    /// 当前待办内容对应哪一版同步记录。中断后重启时，据此判断上次的合并结果是否已经保存
    /// </summary>
    public string? TodoSyncRevision { get; set; }

    public List<FenceData> Fences { get; set; } = [];
    public List<AutoRule> Rules { get; set; } = [];

    /// <summary>
    /// 用户保存的命名布局快照方案
    /// </summary>
    public List<LayoutSnapshot> LayoutSnapshots { get; set; } = [];

    /// <summary>
    /// 按显示器拓扑签名自动记忆的围栏布局映射
    /// </summary>
    public Dictionary<string, List<FenceBoundsSnapshot>> DisplayLayouts { get; set; } = [];
}
