# AI 助手接入指南（MCP）

DeskCorral 自带零依赖的 MCP（Model Context Protocol）stdio 服务端：`DeskCorral.exe --mcp`。
AI 助手（Claude Desktop、Claude Code 等支持 MCP 的客户端）可以直接读写你桌面备忘录围栏里的待办。
DeskCorral 与 AI 客户端之间只在本机通信，不需要额外的服务器或账号；主程序没运行时会离线写入 `%AppData%\DeskCorral\config.json`，下次启动时生效。

> 当前开放的范围：**备忘录 / 待办（可读写）**、**围栏与桌面清单（只读）**，以及**围栏整理（先预览，你在 DeskCorral 里确认后才执行，可撤销）**。MCP 不能移动、删除或改名你的任何文件，也不能删除围栏；返回给 AI 的内容里不包含本地完整路径。

## 1. 接入

把下面的 `C:\\Tools\\DeskCorral\\DeskCorral.exe` 换成你本机 exe 的实际路径。

**Claude Desktop**：编辑 `%AppData%\Claude\claude_desktop_config.json`

```json
{
  "mcpServers": {
    "deskcorral": {
      "command": "C:\\Tools\\DeskCorral\\DeskCorral.exe",
      "args": ["--mcp"]
    }
  }
}
```

**Claude Code**：

```powershell
claude mcp add deskcorral -- "C:\Tools\DeskCorral\DeskCorral.exe" --mcp
```

## 2. 可用工具

| 工具 | 作用 |
| --- | --- |
| `fence_list` | 只读：列出所有围栏的标题、类型、条目数、是否锁定、位置尺寸和配色；`includeItems=true` 时附带条目树 |
| `desktop_list_unorganized` | 只读：列出桌面上还没进围栏的文件和文件夹（名称、扩展名、大小、修改时间），分页返回 |
| `fence_search` | 只读：按关键词跨围栏检索（围栏条目、子组、传送门里的文件、备忘录与待办），和快搜用同一套引擎 |
| `memo_read` | 只读：读取一个备忘录的全文（清单模式转成每行一条） |
| `layout_list_snapshots` | 只读：列出保存过的命名布局方案 |
| `rule_list` | 只读：列出自动归类规则、目标围栏和是否开启实时监听 |
| `display_list` | 只读：列出显示器的分辨率、缩放、可用区域（扣除任务栏）以及每块屏上的围栏，用来规划摆放位置；需要主程序在运行 |
| `organize_get_preferences` | 只读：读取你的整理偏好说明，以及是否允许 AI 整理 |
| `organize_set_preferences` | 更新整理偏好说明（≤2000 字，替换原文）；DeskCorral 弹窗请你确认 |
| `desktop_plan_organize` | 提交整理计划并预览，**不做任何修改**：新建围栏 / 子组、收纳桌面条目、在围栏间移动条目、新建归类规则、指定或调整围栏的位置和大小、修改围栏配色 |
| `desktop_apply_plan` | 执行预览过的计划；DeskCorral 弹窗请你确认（45 秒没点视为取消），返回 `undoId` |
| `desktop_undo_organize` | 撤销一次 AI 整理（默认最近一次，保留最近 5 次）；同样需要你确认 |
| `fence_list_memos` | 列出所有备忘录围栏及待办数量 |
| `todo_list` | 按围栏、状态（all/pending/completed）、优先级、是否逾期查询待办 |
| `todo_add` | 新增一条待办（围栏不存在时自动创建） |
| `todo_batch_add` | 一次写入多条待办，适合会议纪要 / 邮件提炼的行动项 |
| `todo_update` | 改文本、截止日期（`clear` 清除）、提醒时间、优先级、置顶 |
| `todo_complete` | 标记完成 / 取消完成 |
| `todo_delete` | 删除一条待办（只删待办文本，不涉及任何文件） |

## 3. 把会议纪要变成桌面待办

若目标清单已加入多电脑同步，MCP 新增、修改和删除的待办也会同步。只有主程序读写网盘目录；程序关闭时 MCP 只改本机配置，等下次启动再同步。请勿把配置文件放进网盘。所选清单和已删除的内容都会以明文一直留在网盘，第一版不会自动清理。敏感会议请使用未加入同步的清单。提醒按各台电脑的本地时间各触发一次。

把会议纪要粘贴给 AI，然后说：

```text
把里面我要做的事写进桌面「本周」备忘录，有截止日期的带上，最急的标高优先级。
```

待办会直接出现在桌面的「本周」围栏里。之后还可以说“周报那条延到周五，发票那条我已经做完了”。

示例会议纪要（可直接粘贴）：

```text
12/10 周会纪要
- 小王：周四前出 v1.2 的发布说明
- 我：周三前把 Q4 周报发给老板；尽快报销上周出差发票（明天截止，比较急）
- 我：下周一前约设计评审
- 全员：周五前填年度调研问卷
```

## 4. 让 AI 把桌面整理好

接入后可以直接说：

```text
看看我桌面上还有哪些散落的文件，按项目帮我整理进围栏，截图类的以后也自动归过去。
```

AI 的调用顺序：

1. `organize_get_preferences` 读你的整理偏好，`fence_list`（`includeItems=true`）和 `desktop_list_unorganized` 看现状，`display_list` 看有几块屏、每块屏能放围栏的区域，需要时用 `rule_list` 看现有规则。
2. `desktop_plan_organize` 提交计划。这一步只是预览，返回要新建的围栏、每个文件去哪、会跳过哪些操作及原因。
3. AI 把概要告诉你后调用 `desktop_apply_plan`，**DeskCorral 在桌面上弹出确认框**，列出变更，你点「应用」才会执行。
4. 不满意就说“撤销刚才的整理”，AI 调用 `desktop_undo_organize`，确认后恢复原状。撤销时，你在这之后手动放进新围栏的东西会保留，那个围栏也不会被删。

**摆放位置**：AI 可以给新围栏指定位置和大小，也能挪动、缩放已有的围栏，比如“工作类的放主屏左边一列，娱乐的放到副屏”。坐标超出屏幕的，DeskCorral 会自动收回屏幕内；跟其他围栏重叠会在预览里提醒。锁定的围栏和贴边收起的围栏不会被移动。撤销时围栏回到原位，但你之后自己拖过的不会被拉回去。

**配色**：可以说“工作类围栏换成浅色磨砂，娱乐的用深海蓝，透明度都调到 68%”。AI 可以直接用 14 套内置配色（如 `frost-white` 霜白玻璃、`deep-ocean` 深海蓝），也可以给任意 `#RRGGBB` 底色；只给底色时，标题栏颜色会自动搭配。时钟围栏改配色后会退出纯黑卡片样式。撤销时配色恢复原样，你之后自己改过的保留。

想让 AI 记住你的习惯，可以说“**以后都按项目分，截图单独放，『工作』围栏别动**”，AI 会调用 `organize_set_preferences`，确认后保存。你也可以在 设置 › 通用与备份 › AI 助手 里直接查看和修改这段说明，或者关掉 AI 整理、关掉执行前确认。

整理只改围栏结构和规则：文件还在桌面原处，不会被移动、改名或删除；也没有删除围栏、移出条目的工具。写入类工具需要 DeskCorral 正在运行。

其他可以直接问的：

- “我那份报价单放在哪个围栏里？”（`fence_search`）
- “把『会议记录』便签里的行动项整理成待办。”（`memo_read` + `todo_batch_add`）
- “为什么新下载的 PDF 没被自动归类？”（`rule_list`）

> 隐私提示：文件名、扩展名、大小和修改时间会发送给你使用的 AI 服务；完整路径（含 Windows 用户名）不会发送。
