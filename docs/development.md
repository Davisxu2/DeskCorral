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

## 提交代码前请注意

- **不能动用户的文件**：移除条目或删除围栏时，不能删除、移动或改名原文件。
- **主程序不引入第三方 NuGet 包**，测试项目除外。
- **AI 整理必须先预览、再由用户确认、并且能撤销**，返回给 AI 的数据不包含本地完整路径。
- **不要给每个图标加阴影等像素特效**，会明显增加内存占用。
- 隐藏系统桌面图标后，程序退出时必须恢复。
- 改动后请运行全部单元测试。
