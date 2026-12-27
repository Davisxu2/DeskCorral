# 开发说明

DeskCorral 使用 C# 和 WPF（.NET 10）编写，主程序不依赖任何第三方 NuGet 包。

## 环境

- Windows 10 / 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

## 运行与测试

```powershell
# 直接运行
dotnet run --project src\DeskCorral\DeskCorral.csproj

# 编译 Release 版本
dotnet build DeskCorral.slnx -c Release

# 运行全部单元测试
dotnet test DeskCorral.slnx -c Release
```

## 发布

| 配置 | 大小 | 说明 |
| --- | --- | --- |
| `Standalone-win-x64` | 约 59 MB | 单文件，不需要安装 .NET |
| `Lite-win-x64` | 约 0.7 MB | 单文件，需要先安装 .NET 10 桌面运行时 |
| `Standalone-win-arm64` | 约 56 MB | ARM 电脑，不需要安装 .NET |
| `Lite-win-arm64` | 约 1.5 MB | ARM 电脑，需要先安装 ARM64 版 .NET 10 桌面运行时 |

```powershell
dotnet publish src\DeskCorral\DeskCorral.csproj -p:PublishProfile=Standalone-win-x64
```

产物在 `src\DeskCorral\bin\Release\` 下对应的 `Publish-*` 文件夹里。

安装了 [Inno Setup 6](https://jrsoftware.org/isdl.php) 后，可以运行 `.\tools\build-installer.ps1` 生成安装包。

### 发布新版本

1. 修改 `src/DeskCorral/DeskCorral.csproj` 里的 `<Version>`，并新增 `docs/release-notes/v<版本号>.md`。
2. 推送对应的标签，例如 `git tag v1.0.1`、`git push origin v1.0.1`。

GitHub Actions 会运行测试、构建四个版本，并在全新的 Windows 上启动一次程序（`tools/smoke-test.ps1`），全部通过才会发布到 Releases。

## 代码结构

| 目录 | 内容 |
| --- | --- |
| `src/DeskCorral/Models` | 保存到配置文件的数据模型 |
| `src/DeskCorral/Native` | Windows API 调用：桌面层窗口、鼠标钩子、热键、图标提取 |
| `src/DeskCorral/Services` | 业务逻辑：布局、归类规则、搜索、备份、MCP 与命令行 |
| `src/DeskCorral/Views` | 界面 |
| `tests/DeskCorral.Tests` | 单元测试 |

常改的地方：

- 默认围栏与规则：`Services/StorageService.cs` 的 `CreateDefaultSettings()`
- 配色与透明度预设：`Services/FencePalette.cs`
- 吸附与联动缩放：`Services/SnapGeometryHelper.cs`、`Services/FenceLayoutEngine.cs`
- 传送门显示：`FolderPortalService.ScanDirectory` 只保留排序前 400 项；规则、向导和非空快搜用 `EnumerateEntries` 遍历完整目录，不能复用显示上限。
- 图标：`FenceWindow.Items.cs` 按 `FenceItemsView` 报告的可见范围和相邻行加载。主围栏和画布子围栏都按行回收控件。
- 保存：仅内容变化调用 `FenceManager.SaveContent()`；创建、移动、缩放或折叠围栏时调用 `SaveLayout()`，并保留显示拓扑切换保护。`StorageService` 在后台写盘失败后分别等待 300、600、1200 ms 重试。
- 窗口分工：`FenceWindow.*.cs` 按备忘录、时钟、图标、导航和拖放等职责拆分；显示布局见 `FenceManager.Display.cs` / `FenceManager.Arrangement.cs`，桌宠动画与交互见 `DesktopPetWindow.Animation.cs` / `DesktopPetWindow.Interaction.cs`。

## 待办同步

`FenceManager.TodoSync` 在启动和约 30 秒的提醒计时器上串行执行。后台读取专用目录中的 `*todos-*.json`（含网盘冲突副本），回到界面线程后以当时的清单合并，输入后 10 秒内跳过该清单。主程序独占同步流程，CLI/MCP 沿用配置锁。每台电脑只原子替换 `todos-<设备编号>.json`。SHA-256 用于发现内容损坏，不提供加密或身份验证；只选可信目录。电脑名、初始清单标题、待办和已删除内容以明文保留，第一版不自动清理。

`TodoSyncMerger` 按字段记录设备计数和已见写法，文字、截止日、提醒为一组；并发状态取未完成、置顶、更高优先级。删除记录保留原字段，遇到未见的修改时恢复。首次加入按内容和完成状态配对，追加新条目；后续按编号比较。`ReminderNotified` 只在本机记录。退出或删除备忘录不会生成逐条删除。

`TodoSyncService` 首次合并前导出配置目录 `Backups/before-sync-*.ofbackup`，备份含本机密钥，不能上传。`todo-sync-state.json` 预写新旧版本，原子保存含新 revision 的配置后清理旧版本，最后才后台上传。中断后按配置 revision 配对。记录丢失、电脑改名或发现计数回滚时换设备编号重新加入；自己的文件暂不可读时暂停，避免覆盖更新记录。导入及恢复清除关联。v1.0.0、v1.1.0 不认识同步设置，旧版重存后重新加入。

自动测试：`dotnet test DeskCorral.slnx -c Release --filter FullyQualifiedName~TodoSync`，仅使用临时目录和虚构待办。真实网盘另验：OneDrive 和坚果云分别在两台电脑上用独立测试目录，断网并发修改再联网各 20 轮，检查两边结果、冲突副本、仅在线文件与重新下载；丢失和无法解释的重复均应为零。

## 提交代码前请注意

- **不能动用户的文件**：移除条目或删除围栏时，不能删除、移动或改名原文件。
- **主程序不引入第三方 NuGet 包**，测试项目除外。
- **AI 整理必须先预览、再由用户确认、并且能撤销**，返回给 AI 的数据不包含本地完整路径。
- **不要给每个图标加阴影等像素特效**，会明显增加内存占用。
- 隐藏系统桌面图标后，程序退出时必须恢复。
- 改动后请运行全部单元测试。
