# Changelog

本文件记录 DeskCorral 的主要版本演进与工程变更。

## [1.1.0] - 2026-12-27

### 行为变化
- **拖出围栏只复制**：把条目从自定义围栏拖到桌面、文件夹窗口或回收站，不再移动或删除原文件，与文件夹传送门一致。文件原本就在目标位置时，Windows 可能提示同名或生成副本；只想拿掉请用右键“从围栏移除”。围栏内重排和跨围栏移动仍只改引用，拖动光标会带“+”号。

### 修复
- **大目录不再漏文件**：自动归类和首次引导不再只看目录前 400 项，快搜不再只搜每个传送门的前 240 项。传送门仍最多显示 400 项。
- **自动保存失败会重试并提醒**：写盘失败后最多重试 3 次，仍失败时弹出托盘提醒，未写入的更改留在内存里等下次保存；以前会静默丢弃。
- **自动归类监听**：短时间内新增的多个桌面文件合并处理；导入配置时取消旧的监听和引导窗口。
- **快搜**：传送门目录暂时读不到时不再记住不完整的结果，恢复后能重新搜到。

### 性能
- 桌面扫描改到后台执行；围栏图标按可见范围加载，子围栏回收看不见的控件。
- 桌面小宠物空闲时降到 12 帧，睡眠时降到 6 帧。

### 文档
- README 首屏写明围栏只存引用，新增“你的文件会怎样”和“连接 Google 日历”，补充备份、密钥和鼠标监听的说明。
- 常见问题新增“自动保存失败”和“桌面图标被围栏挡住”。

## [1.0.0] - 2026-12-13

首个公开版本。

### 项目改名：OpenFences → DeskCorral
- 仓库、程序名（`DeskCorral.exe`）、命名空间、安装包、PowerShell 模块与 MCP 服务名（`deskcorral`）统一改名。
- **自动迁移**：首次启动时把 `%AppData%\OpenFences` 的配置、贴图、皮肤、Google 日历凭据与自动备份复制到新目录，并接管开机自启和桌面右键入口；旧目录原样保留。旧版仍在运行时会提示先退出。便携模式继续识别 `OpenFences_Data` 与 `OpenFences.portable`。
- **需要手动处理**：AI 客户端里的 MCP 配置要改成新的 `DeskCorral.exe` 路径；PowerShell 脚本里的 `*-OpenFences*` 命令改为 `*-DeskCorral*`。

### 桌面小宠物
- **移除一个内置 3D 形象**：猫咪、小狗与自定义 PNG 皮肤包不受影响；之前选用它的配置会自动换回经典奶白猫，其他设置不变。
- **配置兼容**：遇到本版本不认识的桌宠形象时只回退这一项，不再导致整份配置无法读取。

### Google 日历 · 日程围栏
- **新围栏类型 `FenceKind.Agenda`**：按天分组显示 Google 日历日程（今天 / 明天 / 周几），全天日程置顶、进行中的会议加“进行中”标记、已结束的自动隐藏、待定或未回复的半透明；单击打开 Google 日历网页，右键可复制标题与时间。显示范围 1/3/7/14 天，每分钟本地重排（不联网）。托盘、围栏右键菜单与设置里都能新建。
- **一句话新建日程**：围栏底部输入框实时预览解析结果，回车写入默认日历。`AgendaQuickAddParser` 纯本地解析今天/明天/后天/今晚/明早、周几/下周几、`12月24日`、`2026-12-31`、`12/24`、上午/中午/下午/晚上、`3点半`、`9:30-11:00`、`3-5点`、`10am`，以及“2小时 / 一个半小时 / 45分钟 / 半小时”；没写上午下午时 1–6 点按下午，有时间没日期且时刻已过则顺延到明天，只有日期则为全天。
- **OAuth（零 NuGet）**：`GoogleOAuth` 走 RFC 8252 本机回环 + RFC 7636 PKCE（`TcpListener` 监听 127.0.0.1 随机端口，不需要管理员 URL ACL），校验 `state`；权限只申请 `calendar.calendarlist.readonly` + `calendar.events` + `email`。访问令牌只在内存，401 时自动刷新重试一次；刷新令牌被撤销时提示重新连接。
- **凭据与隐私**：OAuth 客户端与刷新令牌经 `Native/DpapiProtector`（`CryptProtectData`，当前用户）加密写入 `%AppData%\DeskCorral\google-calendar.dat`，不进 `config.json`，导出/便携备份不会带出；断开时向 Google 撤销授权并删除本机令牌。日程只缓存在内存（今天起 15 天）。
- **按需联网**：`GoogleCalendarService` 与 `HttpClient` 懒加载；只有桌面上有日程围栏且已连接时才按 5/15/30 分钟间隔后台同步，删掉最后一个日程围栏即停表。
- **设置 › Google 日历**：连接 / 断开 / 重新授权、OAuth 客户端填写（附 3 步获取指引）、同步间隔、新日程写入哪本日历、跟随 Google 网页勾选或自选显示的日历。
- **测试**：新增 `AgendaQuickAddParserTests`、`GoogleCalendarTests`（排版分组、PKCE RFC 向量、回环接收器、API JSON 解析、DPAPI 凭据往返、假 HTTP 处理器驱动的同步 / 401 重试 / 令牌撤销 / 新建 / 断开）。

### 开源与分发
- **MIT 许可证**：新增 `LICENSE`，README 补充许可证说明。
- **Windows on ARM 原生发布**：新增 `Standalone-win-arm64` / `Lite-win-arm64` 发布配置；`StripNonRuntimeDiagnostics` 改为按前缀剥离 `Microsoft.DiaSymReader.Native.*`，ARM64 包同样不含诊断组件。
- **MCP 只读清单工具（AI 整理第一期）**：新增 `fence_list`（所有围栏与条目树）与 `desktop_list_unorganized`（桌面上未入栏的文件，分页）。只读、不返回本地完整路径（桌面条目以路径哈希 `d:xxxx` 作为引用）；主程序内在后台线程扫描桌面并缓存 5 秒；主程序未运行时离线读取配置。MCP 服务名由 `openfences-todo` 改为 `openfences`；托盘中仍是旧版主程序时，报错会提示重启到新版本。
- **MCP 只读工具第二批**：新增 `fence_search`（复用快搜引擎跨围栏检索，主程序内在 UI 线程取快照、后台线程检索，避免传送门扫盘卡界面）、`memo_read`（便签全文，清单模式转文本，2 万字截断）、`layout_list_snapshots`、`rule_list`（含目标围栏失效标记与实时监听开关）。同样不返回本地路径和网址。快搜的围栏快照方法移到 `FenceSearchService.SnapshotFences` 供两处共用。
- **MCP 围栏整理（AI 整理第二期）**：新增 `desktop_plan_organize`（提交计划并预览，不修改任何东西）、`desktop_apply_plan`（主程序弹出置顶确认框，45 秒无响应视为取消）、`desktop_undo_organize`（撤销最近 5 次之一）。计划支持新建围栏 / 子组、收纳桌面条目、在自定义围栏间移动条目、新建自动归类规则；预览与执行走同一段代码（预览在配置副本上试运行），执行时逐条重新校验，失效的跳过并说明原因。逆操作日志写入 `%AppData%\DeskCorral\undo`；撤销时用户后来放进新围栏 / 子组的内容会保留。只改围栏结构与规则，不触碰磁盘文件；写入类工具需要主程序运行，离线时直接报错。
- **AI 按屏幕摆放围栏**：新增 `display_list`（各显示器的分辨率、缩放、整屏与可用区域、每块屏上的围栏；坐标与围栏同为 DIP，主屏编号为 1；需主程序运行）。整理计划新增 `place` 操作，`create_fence` 也可带 `left/top/width/height`：位置按屏幕可用区域自动收进屏内（最小 200×120），与其他围栏重叠时在预览里提醒，锁定或贴边收起的围栏不能移动。撤销时放回原位，用户之后自己拖过的保留。
- **AI 改围栏配色**：整理计划新增 `style` 操作（`preset` 内置配色 ID，或 `tintColor` / `headerColor` 为 `#RRGGBB`，`opacity` 0.10–0.95；只给底色时按预设或明暗自动搭配标题栏色），`fence_list` 同时返回每个围栏当前的配色。同样经确认执行，撤销时恢复原配色（用户之后改过的保留）。
- **整理偏好**：新增 `organize_get_preferences` / `organize_set_preferences`，以及 设置 › 通用与备份 › AI 助手 卡片（允许 AI 整理、执行前确认、偏好说明 ≤2000 字）。AI 更新偏好同样要用户确认。IPC 单行上限由 64 KB 提高到 256 KB 以容纳 500 条操作的计划。
- **MCP 接入文档**：新增 `docs/mcp.md`（Claude Desktop / Claude Code 接入与工具清单），README 增加“让 AI 整理桌面”一节。

### 新增功能（面向桌面整理高频市场需求）
- **全局 Peek 瞬时呼出（`Win + Shift + F`）**：基于零钩子开销的 Win32 `RegisterHotKey`，无需最小化当前窗口即可一键将所有桌面围栏置顶浮现；支持 260ms 焦点切换宽限期、自动保留并恢复 Quick-Hide 状态，以及按 `Esc`/启动文件/点击外部窗口自动沉回桌面底层。
- **跨围栏 Spotlight 全局快搜（`Ctrl + Shift + Space`）**：新增 `FenceSearchService` 与亚克力悬浮窗 `QuickSearchWindow`，支持多词匹配与模糊相关性排序，覆盖自定义围栏条目、文件夹传送门实时文件、备忘录正文/待办清单及围栏标题；支持 `Enter` 启动/聚焦高亮与 `Ctrl + Enter` 在资源管理器定位。
- **投屏与会议隐私遮罩模式（Privacy Mode）**：零像素着色器开销的纯 WPF 自适应深/浅遮罩层，一键遮蔽所有围栏内容（支持悬停临时查看、编辑备忘录与拖放自动解除），保护投屏与录屏隐私且绝不改动原文件。
- **单击直接打开图标**：可选开启 `SingleClickToOpen`（按住 `Ctrl`/`Shift` 点击保留选中、拖动自动抑制误启动）。
- **多显示器拓扑自动适应与命名布局快照**：监听 `SystemEvents.DisplaySettingsChanged`（450ms 防抖），按显示器拓扑签名自动保存与恢复各屏布局；支持保存/切换/删除多个命名布局方案，以及一键“拉回屏外围栏”。
- **围栏整理增强**：支持自定义围栏与文件夹传送门多维度排序（手动/名称/修改时间/扩展名/大小、升降序）、围栏内快速过滤、同围栏拖拽重排、文件夹传送门隐藏文件显示开关与失效快捷方式一键无损清理。
- **桌面小组件与趣味陪伴**：内置桌面时钟（农历干支/12-24h/秒显/纯黑卡片）、备忘录（纯文本与待办清单无损互转）与桌面打字小猫。
- **macOS 风格设置中心与动态托盘菜单**：在 `SettingsWindow` 中新增「全局快捷键与效率启动」「投屏与隐私保护」「多屏拓扑与命名布局快照」卡片，带热键冲突提示与即时体验入口；在 `TrayIconService` 与围栏右键菜单中同步接入所有新能力。

### 修复与加固
- 配置向前兼容：读到本版本不认识的围栏类型（如新版本写入的日程围栏）时，只把该围栏降级为普通围栏并在 `unrecognizedKind` 记住原类型，其余布局照常加载（原文件另留备份）；换回认识该类型的版本后自动还原。此前会把整份配置当作损坏并重置为默认布局。
- 修复 `FenceWindow.ApplySnapshotBounds` 在应用折叠态快照时因 `MinHeight` 设置滞后导致 36px 高度被夹紧为 140px 的问题。
- 修复 Quick-Hide 状态下通过 Peek 临时呼出围栏时透明度同步判断遗漏 `_isPeekTopmost` 的问题。
- 修复隐私遮罩开启且关闭悬停查看时，折叠围栏 Hover Peek 误露内容的问题。
- 修复 `QuickSearchWindow` 点击结果列表滚动条误触发启动的问题，并增加小屏尺寸自适应夹紧。
- 修复导入跨设备配置（`ReloadAllFromSettings`）后缺少屏幕越界校准与隐私状态同步事件的问题。

### 测试与构建验证
- 新增 `FenceSearchServiceTests`、`DisplayTopologyHelperTests`、`GlobalHotkeyServiceTests`、`FenceItemHelperTests`，并扩展 `StorageServiceTests` 与 `FolderPortalServiceTests`；全部 **72 项** xUnit 测试通过（Release 0 警告 0 错误）。
- 验证 `Lite-win-x64`（单文件 ~0.69 MB）与 `Standalone-win-x64`（自包含单文件 ~59.0 MB）均无 PDB 与非运行时诊断文件泄漏。
