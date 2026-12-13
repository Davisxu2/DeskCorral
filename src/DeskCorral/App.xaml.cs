using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\DeskCorral_SingleInstance_Mutex";
    public const string IpcPipeName = CliRunner.IpcPipeName;
    private const int MaxIpcLineLength = 256 * 1024; // AI 整理计划最多 500 条操作

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _ipcCts;
    private FenceManager? _fenceManager;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigureGlobalAnimationFrameRate();

        bool openSettingsRequested = e.Args.Any(a =>
            a.Equals("--settings", StringComparison.OrdinalIgnoreCase));

        bool newFenceRequested = e.Args.Any(a => a.Equals("--new-fence", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            TrySignalRunningInstance(newFenceRequested ? "NEW_FENCE_AT_CURSOR" : "OPEN_SETTINGS");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show($"发生未处理的异常：\n{args.Exception.Message}", "DeskCorral",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        if (!TryMigrateFromLegacy())
        {
            Shutdown();
            return;
        }

        _fenceManager = new FenceManager();
        try
        {
            _fenceManager.Start(openSettingsOnStart: openSettingsRequested, createFenceAtCursorOnStart: newFenceRequested);
        }
        catch (ConfigUnreadableException ex)
        {
            // 配置文件暂时读不到：直接退出且不写盘，避免默认配置覆盖用户布局。
            // 注意不能调用 FenceManager.Dispose()——它会把内存中尚为空的 Settings 存盘。
            _fenceManager = null;
            MessageBox.Show(
                $"{ex.Message}\n\n配置文件可能正被其他程序占用。为保护你的围栏布局，DeskCorral 不会改动它，请稍后重新启动。",
                "DeskCorral", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        StartIpcServer();
    }

    /// <summary>从旧名 OpenFences 升级。返回 false 表示应中止启动（旧版仍在运行，或旧配置没能完整复制）。</summary>
    private static bool TryMigrateFromLegacy()
    {
        if (LegacyMigration.IsLegacyInstanceRunning())
        {
            MessageBox.Show(
                "旧版 OpenFences 还在运行。\n\n请先从托盘图标退出旧版，再启动 DeskCorral，你的围栏和设置会自动带过来。",
                "DeskCorral", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        try
        {
            LegacyMigration.MigrateUserData();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"{ex.Message}\n\n没能把旧版 OpenFences 的配置复制过来。旧配置没有被改动，请稍后重新启动 DeskCorral。",
                "DeskCorral", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        AutoStartService.MigrateLegacyEntry();
        return true;
    }

    /// <summary>
    /// 解除 WPF 内置 Timeline 默认 60fps 封顶，使菜单淡入、悬浮动效与所有未单独覆写的动画默认匹配显示器最高刷新率。
    /// </summary>
    private static void ConfigureGlobalAnimationFrameRate()
    {
        try
        {
            int renderTier = RenderCapability.Tier >> 16;
            int maxHz = Win32Interop.GetMaxDisplayRefreshRateHz();
            int targetFps = RenderPerformancePolicy.GetRecommendedAnimationFrameRate(maxHz, renderTier);
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(Timeline),
                new FrameworkPropertyMetadata { DefaultValue = targetFps });
        }
        catch
        {
            // 若元数据已覆写或渲染环境受限，各窗口仍会在单条动画上显式设置 DesiredFrameRate
        }
    }

    private void StartIpcServer()
    {
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;
        PipeSecurity pipeSecurity = CreateCurrentUserPipeSecurity();

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = NamedPipeServerStreamAcl.Create(
                        IpcPipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        inBufferSize: 4096,
                        outBufferSize: 4096,
                        pipeSecurity: pipeSecurity);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    var accepted = server;
                    server = null;
                    _ = HandleIpcClientAsync(accepted, token);
                }
                catch (OperationCanceledException)
                {
                    server?.Dispose();
                    break;
                }
                catch
                {
                    server?.Dispose();
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    private async Task HandleIpcClientAsync(NamedPipeServerStream server, CancellationToken token)
    {
        await using (server.ConfigureAwait(false))
        {
            try
            {
                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                using var reader = new StreamReader(server, utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                using var writer = new StreamWriter(server, utf8NoBom, bufferSize: 4096, leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                };

                var (line, tooLong) = await ReadLineBoundedAsync(reader, MaxIpcLineLength, token).ConfigureAwait(false);
                if (tooLong)
                {
                    var err = new IpcCommandResponse { Ok = false, Error = "IPC 请求超出 64 KB 上限" };
                    await writer.WriteLineAsync(JsonSerializer.Serialize(err, IpcJsonContext.Compact.IpcCommandResponse)).ConfigureAwait(false);
                    return;
                }
                if (string.IsNullOrWhiteSpace(line))
                    return;

                if (string.Equals(line.Trim(), "OPEN_SETTINGS", StringComparison.OrdinalIgnoreCase))
                {
                    _ = Dispatcher.BeginInvoke(() => _fenceManager?.OpenSettingsWindow());
                    return;
                }

                if (string.Equals(line.Trim(), "NEW_FENCE_AT_CURSOR", StringComparison.OrdinalIgnoreCase))
                {
                    _ = Dispatcher.BeginInvoke(() => _fenceManager?.CreateFenceAtCursor());
                    return;
                }

                IpcCommandRequest? req;
                try
                {
                    req = JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcCommandRequest);
                }
                catch
                {
                    var parseErr = new IpcCommandResponse { Ok = false, Error = "无效的 IPC JSON 请求" };
                    await writer.WriteLineAsync(JsonSerializer.Serialize(parseErr, IpcJsonContext.Default.IpcCommandResponse)).ConfigureAwait(false);
                    return;
                }

                if (req == null)
                    return;

                // 桌面扫描是磁盘 IO：在管道后台线程先做完，UI 线程只做内存比对
                IReadOnlyList<DesktopEntry>? desktopSnapshot =
                    FenceInventoryService.NeedsDesktopScan(req) || OrganizePlanService.NeedsDesktopScan(req.Op)
                    ? await Task.Run(SystemDesktopInventory.Shared.Scan, token).ConfigureAwait(false)
                    : null;

                IpcCommandResponse resp;
                if (FenceInventoryService.IsSearch(req))
                {
                    // 检索可能扫描传送门目录（甚至网络盘）：UI 线程只取快照，检索放到后台线程
                    var fences = await Dispatcher.InvokeAsync(() =>
                        _fenceManager == null ? null : FenceSearchService.SnapshotFences(_fenceManager.Settings.Fences));
                    resp = fences == null
                        ? new IpcCommandResponse { Ok = false, Error = "主管理器尚未就绪" }
                        : await Task.Run(() => FenceInventoryService.Search(fences, req), token).ConfigureAwait(false);
                }
                else
                {
                    resp = await Dispatcher.InvokeAsync(() =>
                    {
                        if (_fenceManager == null)
                            return new IpcCommandResponse { Ok = false, Error = "主管理器尚未就绪" };
                        return _fenceManager.ExecuteIpcCommand(req, desktopSnapshot);
                    });
                }

                string respJson = JsonSerializer.Serialize(resp, IpcJsonContext.Compact.IpcCommandResponse);
                await writer.WriteLineAsync(respJson).ConfigureAwait(false);
            }
            catch
            {
                // 客户端中途断开时静默清理
            }
        }
    }

    private static async Task<(string? Line, bool TooLong)> ReadLineBoundedAsync(
        StreamReader reader,
        int maxLength,
        CancellationToken token)
    {
        var sb = new StringBuilder();
        char[] ch = new char[1];
        while (await reader.ReadAsync(ch.AsMemory(), token).ConfigureAwait(false) > 0)
        {
            char c = ch[0];
            if (c == '\n')
                break;
            if (c == '\r')
                continue;
            if (sb.Length >= maxLength)
                return (null, true);
            sb.Append(c);
        }
        return sb.Length == 0 ? (null, false) : (sb.ToString(), false);
    }

    private static PipeSecurity CreateCurrentUserPipeSecurity()
    {
        SecurityIdentifier currentUserSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Cannot resolve current user SID.");

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            currentUserSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        return security;
    }

    private static void TrySignalRunningInstance(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                IpcPipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(500);
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var writer = new StreamWriter(client, utf8NoBom) { AutoFlush = true, NewLine = "\n" };
            writer.WriteLine(command);
        }
        catch
        {
            // 已运行实例未就绪时静默退出
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _ipcCts?.Cancel();
        _ipcCts?.Dispose();
        _fenceManager?.Dispose();
        if (_ownsMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
