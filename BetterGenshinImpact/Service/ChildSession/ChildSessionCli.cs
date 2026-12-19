using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Helpers;
using Serilog;

namespace BetterGenshinImpact.Service.ChildSession;

/// <summary>
/// 命令行入口：BetterGI.exe startChildSession
/// 由主实例创建并隐藏「桌面分身」，供外部程序无人值守调用，不依赖任何界面点击。
/// </summary>
internal static class ChildSessionCli
{
    /// <summary>附加参数 show：创建后显示桌面分身窗口（可观看画面），默认隐藏。</summary>
    private const string ShowArg = "show";
    private static int _running;

    public static async Task RunStartAndHideAsync(string[]? childArgs = null)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            Log.Information("[CLI] startChildSession 正在处理中，忽略重复请求");
            return;
        }

        try
        {
            var service = App.GetService<ChildSessionService>();
            if (service is null)
            {
                Log.Warning("[CLI] 未获取到 ChildSessionService，无法创建桌面分身");
                return;
            }

            var showWindow = (childArgs ?? []).Any(a => string.Equals(a, ShowArg, StringComparison.OrdinalIgnoreCase));

            if (service.HasActiveOwnedChildSession() && service.ConnectedState == 1)
            {
                Log.Information("[CLI] 桌面分身已连接 session={SessionId}", service.ChildSessionId);
                ApplyWindowVisibility(service, showWindow);
                return;
            }

            // 注意：不能用 CommandLineOptions.Instance —— 激活参数被转发时，
            // Instance 是本进程自己的启动参数，必须用调用方传进来的（解析后的转发参数）
            var extra = (childArgs ?? []).Where(a => !string.Equals(a, ShowArg, StringComparison.OrdinalIgnoreCase)).ToArray();
            service.ExtraChildSessionArguments = extra.Length > 0 ? string.Join(" ", extra) : null;
            Log.Information("[CLI] 开始创建桌面分身 (startChildSession) childArgs={Args}",
                service.ExtraChildSessionArguments ?? "(none)");
            await service.StartAsync();

            if (service.HasActiveOwnedChildSession())
            {
                ApplyWindowVisibility(service, showWindow);
                Log.Information("[CLI] 桌面分身已就绪 session={SessionId} state={State} window={Window}",
                    service.ChildSessionId, service.ConnectedState, showWindow ? "visible" : "hidden");
            }
            else
            {
                Log.Warning("[CLI] 桌面分身创建失败 state={State} status={Status}",
                    service.ConnectedState, service.StatusText);
            }

        }
        catch (Exception ex)
        {
            Log.Error(ex, "[CLI] 创建桌面分身失败");
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    /// <summary>按需显示/隐藏桌面分身窗口；主窗口始终最小化，避免挡住分身画面。</summary>
    private static void ApplyWindowVisibility(ChildSessionService service, bool show)
    {
        if (show)
        {
            MinimizeMainWindow();
            service.ShowWindow();
            Log.Information("[CLI] 桌面分身窗口已显示（可观看画面）session={SessionId}", service.ChildSessionId);
        }
        else
        {
            service.HideWindow();
            Log.Information("[CLI] 桌面分身窗口已隐藏（不占用屏幕）session={SessionId}", service.ChildSessionId);
            MinimizeMainWindow();
        }
    }

    private static void MinimizeMainWindow()
    {
        try
        {
            if (Application.Current?.MainWindow is { } main)
            {
                main.WindowState = WindowState.Minimized;
            }
        }
        catch
        {
            // 窗口状态不影响分身连接
        }
    }
}
