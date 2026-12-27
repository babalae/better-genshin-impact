using Microsoft.Extensions.Logging;
using System;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>对外操作切换线程和开始后台工作的公共方法。</summary>
internal static class ExternalDispatch
{
    /// <summary>在 UI 线程执行并返回结果；没有 WPF 应用时（单元测试）直接执行。</summary>
    public static Task<T> OnUiAsync<T>(Func<T> action)
        => Application.Current is { } application ? application.Dispatcher.InvokeAsync(action).Task : Task.FromResult(action());

    /// <summary>在 UI 线程执行。</summary>
    public static Task OnUiAsync(Action action) => OnUiAsync(() =>
    {
        action();
        return true;
    });

    /// <summary>在 UI 线程执行异步方法并等待完成。</summary>
    public static async Task OnUiAsync(Func<Task> action) => await (await OnUiAsync<Task>(action).ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>开始一项后台工作，不等待完成；失败时写日志。</summary>
    /// <param name="logger">日志。</param>
    /// <param name="name">写入日志的工作名称。</param>
    /// <param name="action">后台工作。</param>
    public static void RunInBackground(ILogger logger, string name, Func<Task> action) => _ = Task.Run(async () =>
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "对外接口的后台工作失败：{Name}", name);
        }
    });
}
