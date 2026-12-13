using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DeskCorral.Native;

namespace DeskCorral.Services;

/// <summary>
/// 轻量无 WPF 依赖的本机 CLI 执行器（在 Program.Main 中于加载任何 WPF 程序集前运行）。
/// 优先通过当前用户隔离 Named Pipe 转发给运行中的 DeskCorral 实例；未运行时自动回退至离线读写 config.json。
/// </summary>
public static class CliRunner
{
    public const string IpcPipeName = "DeskCorral_SingleInstance_IPC";
    public const string SingleInstanceMutexName = @"Local\DeskCorral_SingleInstance_Mutex";

    private const int STD_OUTPUT_HANDLE = -11;
    private const int ATTACH_PARENT_PROCESS = -1;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteConsoleW(
        IntPtr hConsoleOutput,
        string lpBuffer,
        uint nNumberOfCharsToWrite,
        out uint lpNumberOfCharsWritten,
        IntPtr lpReserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static bool IsHeadlessInvocation(string[] args)
    {
        if (args == null || args.Length == 0)
            return false;

        string first = args[0].Trim().ToLowerInvariant();
        return first is "todo" or "memo" or "fence" or "--mcp" or "mcp"
            or "--uninstall-cleanup" or "--help" or "-h" or "--version" or "-v";
    }

    public static int Run(string[] args)
    {
        string first = args[0].Trim().ToLowerInvariant();
        if (first is "--mcp" or "mcp")
        {
            return McpStdioServer.RunAsync().GetAwaiter().GetResult();
        }

        if (first == "--uninstall-cleanup")
        {
            return RunUninstallCleanup();
        }

        if (first is "--help" or "-h")
        {
            WriteTextOutput(BuildHelpText());
            return 0;
        }

        if (first is "--version" or "-v")
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            WriteTextOutput(ver != null ? $"DeskCorral {ver.Major}.{ver.Minor}.{ver.Build}" : "DeskCorral");
            return 0;
        }

        var (req, jsonMode, parseError) = ParseCommandLine(args);
        if (parseError != null || req == null)
        {
            if (jsonMode)
            {
                var errResp = new IpcCommandResponse { Ok = false, Error = parseError ?? "无效参数" };
                WriteTextOutput(JsonSerializer.Serialize(errResp, IpcJsonContext.Compact.IpcCommandResponse));
            }
            else
            {
                WriteTextOutput($"错误：{parseError ?? "无效参数"}\n\n{BuildHelpText()}");
            }
            return 1;
        }

        var response = DispatchCommand(req);
        if (jsonMode)
        {
            WriteTextOutput(JsonSerializer.Serialize(response, IpcJsonContext.Compact.IpcCommandResponse));
        }
        else
        {
            WriteTextOutput(FormatHumanReadable(req.Op, response));
        }
        return response.Ok ? 0 : 1;
    }

    /// <summary>
    /// 解析 CLI 参数为标准化 IPC 请求（公开静态方法，供单元测试直接覆盖）。
    /// </summary>
    public static (IpcCommandRequest? Request, bool JsonOutput, string? Error) ParseCommandLine(string[] args)
    {
        if (args.Length == 0)
            return (null, false, "缺少子命令");

        bool jsonOutput = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
        string root = args[0].Trim().ToLowerInvariant();
        string sub = args.Length > 1 ? args[1].Trim().ToLowerInvariant() : string.Empty;

        if (root == "fence" && sub == "list")
        {
            return (new IpcCommandRequest { Op = "fence.list" }, jsonOutput, null);
        }

        if (root is not ("todo" or "memo"))
        {
            return (null, jsonOutput, $"未知命令：{args[0]}");
        }

        if (string.IsNullOrEmpty(sub) || sub is "--help" or "-h")
        {
            return (null, jsonOutput, "请指定子命令：list / add / update / done / undo / delete");
        }

        var req = new IpcCommandRequest();
        var positional = new List<string>();

        for (int i = 2; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase)) continue;
            if (arg.Equals("--overdue", StringComparison.OrdinalIgnoreCase)) { req.OverdueOnly = true; continue; }
            if (arg.Equals("--pin", StringComparison.OrdinalIgnoreCase)) { req.IsPinned = true; continue; }
            if (arg.Equals("--unpin", StringComparison.OrdinalIgnoreCase)) { req.IsPinned = false; continue; }
            if (arg.Equals("--undo", StringComparison.OrdinalIgnoreCase)) { req.Completed = false; continue; }

            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length)
                    return (null, jsonOutput, $"参数 {arg} 缺少值");

                string val = args[++i];
                switch (arg.ToLowerInvariant())
                {
                    case "--fence": req.Fence = val; break;
                    case "--id": req.Id = val; break;
                    case "--text": req.Text = val; break;
                    case "--status": req.Status = val; break;
                    case "--priority": req.Priority = val; break;
                    case "--due": req.DueDate = val; break;
                    case "--remind": req.ReminderAt = val; break;
                    default:
                        return (null, jsonOutput, $"未知选项：{arg}");
                }
                continue;
            }

            positional.Add(arg);
        }

        switch (sub)
        {
            case "list":
                req.Op = "todo.list";
                return (req, jsonOutput, null);

            case "add":
                if (string.IsNullOrWhiteSpace(req.Text) && positional.Count > 0)
                    req.Text = string.Join(" ", positional);
                if (string.IsNullOrWhiteSpace(req.Text))
                    return (null, jsonOutput, "todo add 需要提供 --text 或待办正文");
                req.Op = "todo.add";
                return (req, jsonOutput, null);

            case "batch-add":
            {
                string rawJson = positional.Count > 0 ? positional[0] : ReadAllStdin();
                if (string.IsNullOrWhiteSpace(rawJson))
                    return (null, jsonOutput, "todo batch-add 需要通过参数或标准输入提供 JSON 数组");
                try
                {
                    req.Items = JsonSerializer.Deserialize(rawJson, IpcJsonContext.Default.ListTodoBatchInputItem);
                }
                catch
                {
                    return (null, jsonOutput, "batch-add JSON 格式无效");
                }
                req.Op = "todo.batchAdd";
                return (req, jsonOutput, null);
            }

            case "update":
            case "edit":
                if (string.IsNullOrWhiteSpace(req.Id) && positional.Count > 0)
                    req.Id = positional[0];
                req.Op = "todo.update";
                return (req, jsonOutput, null);

            case "done":
            case "complete":
                if (string.IsNullOrWhiteSpace(req.Id) && string.IsNullOrWhiteSpace(req.Text) && positional.Count > 0)
                    req.Id = positional[0];
                req.Op = "todo.complete";
                req.Completed ??= true;
                return (req, jsonOutput, null);

            case "undo":
                if (string.IsNullOrWhiteSpace(req.Id) && string.IsNullOrWhiteSpace(req.Text) && positional.Count > 0)
                    req.Id = positional[0];
                req.Op = "todo.complete";
                req.Completed = false;
                return (req, jsonOutput, null);

            case "delete":
            case "rm":
                if (string.IsNullOrWhiteSpace(req.Id) && string.IsNullOrWhiteSpace(req.Text) && positional.Count > 0)
                    req.Id = positional[0];
                req.Op = "todo.delete";
                return (req, jsonOutput, null);

            default:
                return (null, jsonOutput, $"未知子命令：{sub}");
        }
    }

    /// <summary>
    /// 优先通过当前用户 Named Pipe 连接运行中的 DeskCorral GUI 实例；未启动时自动回退至离线原子读写 config.json。
    /// </summary>
    public static IpcCommandResponse DispatchCommand(IpcCommandRequest request)
    {
        using var client = new NamedPipeClientStream(
            ".",
            IpcPipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            client.Connect(1500);
        }
        catch
        {
            // 管道连不上：只有确认主程序未运行时才允许离线直写 config.json，
            // 否则主程序会用内存中的旧配置覆盖本次修改（静默丢失）。
            if (IsGuiInstanceRunning())
            {
                return new IpcCommandResponse
                {
                    Ok = false,
                    Error = "DeskCorral 正在运行但暂未响应，请稍后重试（未做任何修改）。"
                };
            }
            return ExecuteOfflineFallback(request);
        }

        // 请求一旦发出，主程序可能已经执行；此后任何失败都不能再离线重做，否则会重复执行
        try
        {
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var writer = new StreamWriter(client, utf8NoBom, bufferSize: 4096, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };
            using var reader = new StreamReader(client, utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);

            string payload = JsonSerializer.Serialize(request, IpcJsonContext.Default.IpcCommandRequest);
            writer.WriteLine(payload);

            string? line = reader.ReadLine();
            if (!string.IsNullOrWhiteSpace(line))
            {
                var resp = JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcCommandResponse);
                if (resp != null)
                    return AnnotateOutdatedInstance(request, resp);
            }
        }
        catch
        {
            // 落到下方统一的“结果未知”应答
        }

        return new IpcCommandResponse
        {
            Ok = false,
            Error = "已发送给运行中的 DeskCorral，但未收到应答；请用 todo list 确认结果后再决定是否重试。"
        };
    }

    /// <summary>主程序单实例互斥体存在即视为 GUI 正在运行（含启动中、管道尚未就绪的阶段）。</summary>
    public static bool IsGuiInstanceRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(SingleInstanceMutexName, out var existing))
            {
                existing.Dispose();
                return true;
            }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int RunUninstallCleanup()
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                IpcPipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(600);

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var writer = new StreamWriter(client, utf8NoBom, bufferSize: 1024, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };
            using var reader = new StreamReader(client, utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);

            string payload = JsonSerializer.Serialize(
                new IpcCommandRequest { Op = "app.shutdownAndRestore" },
                IpcJsonContext.Compact.IpcCommandRequest);
            writer.WriteLine(payload);
            _ = reader.ReadLine();
        }
        catch
        {
            // 未运行或正在退出时直接继续执行本机无痕清理
        }

        WaitForSingleInstanceExit(timeoutMs: 2000);
        DesktopIconRestoreHelper.SetDesktopIconsVisible(true);
        AutoStartService.SetEnabled(false);
        DesktopContextMenuService.SetEnabled(false);

        WriteTextOutput("已安全恢复系统原生桌面图标并清除自启与桌面右键入口（保留您的个人配置与原始文件）。");
        return 0;
    }

    private static void WaitForSingleInstanceExit(int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                using var m = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
                if (createdNew)
                {
                    m.ReleaseMutex();
                    return;
                }
            }
            catch
            {
                return;
            }
            Thread.Sleep(80);
        }
    }

    /// <summary>
    /// CLI/MCP 已升级而托盘里仍是旧版主程序时，旧版会回“不支持的操作”：补一句可操作的提示，避免用户误以为功能坏了。
    /// </summary>
    public static IpcCommandResponse AnnotateOutdatedInstance(IpcCommandRequest request, IpcCommandResponse response)
    {
        if (!response.Ok &&
            (FenceInventoryService.IsInventoryOp(request.Op) || OrganizePlanService.IsOrganizeOp(request.Op) ||
             FenceInventoryService.IsDisplayListOp(request.Op)) &&
            response.Error?.StartsWith("不支持的操作", StringComparison.Ordinal) == true)
        {
            response.Error += "（正在运行的 DeskCorral 是旧版本，请从托盘退出后启动新版本再试）";
        }
        return response;
    }

    private static IpcCommandResponse ExecuteOfflineFallback(IpcCommandRequest request)
    {
        if (FenceInventoryService.IsDisplayListOp(request.Op))
        {
            return new IpcCommandResponse { Ok = false, Error = "读取显示器信息需要 DeskCorral 正在运行，请先启动 DeskCorral 再试。" };
        }

        // AI 整理必须由用户在主程序里确认，不能离线直写配置
        if (OrganizePlanService.IsOrganizeOp(request.Op))
        {
            return new IpcCommandResponse { Ok = false, Error = "AI 整理需要 DeskCorral 正在运行（要在程序里请你确认），请先启动 DeskCorral 再试。" };
        }

        using var fileLock = new Mutex(initiallyOwned: false, ConfigFileStore.ConfigFileMutexName);
        bool locked = false;
        try
        {
            try
            {
                locked = fileLock.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (AbandonedMutexException)
            {
                locked = true; // 上一个持有者异常退出，锁已转交给本进程
            }
            if (!locked)
            {
                return new IpcCommandResponse { Ok = false, Error = "配置文件正被其他 DeskCorral 进程占用，请稍后重试（未做任何修改）。" };
            }

            // 等锁期间主程序可能已启动：此时直写会被主程序覆盖，改为报错
            if (IsGuiInstanceRunning())
            {
                return new IpcCommandResponse { Ok = false, Error = "DeskCorral 刚刚启动，请稍后重试（未做任何修改）。" };
            }

            if (LegacyMigration.IsLegacyInstanceRunning())
            {
                return new IpcCommandResponse { Ok = false, Error = "旧版 OpenFences 还在运行，请先从托盘退出旧版并启动 DeskCorral（未做任何修改）。" };
            }
            LegacyMigration.MigrateUserData();

            var store = new ConfigFileStore();
            var settings = store.Load();

            if (FenceInventoryService.IsInventoryOp(request.Op))
            {
                // 只读清单：不写回配置
                var inventoryResp = FenceInventoryService.Execute(settings, request, SystemDesktopInventory.Shared.Scan);
                inventoryResp.OfflineMode = true;
                return inventoryResp;
            }

            var result = TodoCommandService.Execute(settings, request);
            if (result.Mutated)
            {
                store.SaveNow(settings);
            }
            result.Response.OfflineMode = true;
            return result.Response;
        }
        catch (Exception ex)
        {
            return new IpcCommandResponse { Ok = false, Error = $"本机执行失败：{ex.Message}" };
        }
        finally
        {
            if (locked)
            {
                try { fileLock.ReleaseMutex(); } catch { /* ignore */ }
            }
        }
    }

    private static string ReadAllStdin()
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var reader = new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static void WriteTextOutput(string text)
    {
        IntPtr stdOut = GetStdHandle(STD_OUTPUT_HANDLE);
        if (stdOut != IntPtr.Zero && stdOut != new IntPtr(-1))
        {
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var writer = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom, bufferSize: 4096, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };
            writer.WriteLine(text);
            return;
        }

        if (AttachConsole(ATTACH_PARENT_PROCESS))
        {
            IntPtr conOut = CreateFileW(
                "CONOUT$",
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);
            if (conOut != IntPtr.Zero && conOut != new IntPtr(-1))
            {
                try
                {
                    string output = text.EndsWith('\n') ? text : text + Environment.NewLine;
                    WriteConsoleW(conOut, output, (uint)output.Length, out _, IntPtr.Zero);
                }
                finally
                {
                    CloseHandle(conOut);
                }
            }
        }
    }

    private static string FormatHumanReadable(string op, IpcCommandResponse resp)
    {
        if (!resp.Ok)
            return $"失败：{resp.Error ?? "未知错误"}";

        var sb = new StringBuilder();
        if (op == "fence.list" && resp.Fences != null)
        {
            foreach (var f in resp.Fences)
            {
                sb.AppendLine($"[{f.Id[..Math.Min(8, f.Id.Length)]}] {f.Title}  ({f.Mode}) · 待办 {f.PendingCount} 未完成 / {f.TotalCount} 总计{(f.OverdueCount > 0 ? $" · {f.OverdueCount} 已逾期" : "")}");
            }
            if (resp.Fences.Count == 0)
                sb.AppendLine("暂无备忘录围栏。");
            return sb.ToString().TrimEnd();
        }

        if (resp.Todos != null)
        {
            foreach (var t in resp.Todos)
            {
                string mark = t.IsCompleted ? "[x]" : "[ ]";
                string shortId = t.Id[..Math.Min(8, t.Id.Length)];
                string meta = string.Empty;
                if (!string.IsNullOrWhiteSpace(t.DueDate))
                    meta += $"  截止:{t.DueDate}";
                if (!string.IsNullOrWhiteSpace(t.ReminderAt))
                    meta += $"  提醒:{t.ReminderAt.Replace('T', ' ')}";
                if (t.Priority != "None")
                    meta += $"  [{t.Priority}]";
                sb.AppendLine($"{mark} {shortId}  ({t.FenceTitle}) {t.Text}{meta}");
            }
            if (resp.Todos.Count == 0)
                sb.AppendLine("没有匹配的待办事项。");
            return sb.ToString().TrimEnd();
        }

        return resp.Message ?? "操作已完成";
    }

    private static string BuildHelpText() =>
        """
        DeskCorral 本机 CLI & MCP 接口（纯本机 Named Pipe，无需服务器）

        用法：
          DeskCorral.exe fence list [--json]    列出备忘录围栏及待办数量
          DeskCorral.exe todo list [--fence <标题/ID>] [--status all|pending|completed] [--priority high|medium|none] [--overdue] [--json]
          DeskCorral.exe memo list 与 todo list 等价，支持相同的筛选和输出选项。
          DeskCorral.exe todo add --text "<内容>" [--fence <标题>] [--due yyyy-MM-dd|today|tomorrow] [--remind "yyyy-MM-dd HH:mm"|HH:mm] [--priority high|medium|none] [--pin] [--json]
          DeskCorral.exe todo batch-add [--fence <标题>] '<JSON数组>' [--json]
          DeskCorral.exe todo update --id <ID或前缀> [--text "<新内容>"] [--due <日期|clear>] [--remind <时间|clear>] [--priority <级别>] [--pin|--unpin] [--json]
          DeskCorral.exe todo done <ID或前缀> [--json]
          DeskCorral.exe todo undo <ID或前缀> [--json]
          DeskCorral.exe todo delete <ID或前缀> [--json]
          DeskCorral.exe --mcp                以标准 MCP stdio JSON-RPC 服务模式运行
          DeskCorral.exe --uninstall-cleanup  安全退出主程序、恢复原生桌面图标并清理自启与桌面右键入口

        PowerShell 脚本建议加管道或 --json，如：
          & DeskCorral.exe todo list --json | ConvertFrom-Json
        """;
}
