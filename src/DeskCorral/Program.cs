using System.Runtime.CompilerServices;
using DeskCorral.Services;

namespace DeskCorral;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (CliRunner.IsHeadlessInvocation(args))
        {
            return CliRunner.Run(args);
        }

        return RunWpfApplication();
    }

    // 独立非内联方法确保 CLI / MCP 模式下完全不触发 WPF 程序集 JIT 与初始化加载
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWpfApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
