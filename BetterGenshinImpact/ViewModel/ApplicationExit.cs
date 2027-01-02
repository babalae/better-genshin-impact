using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages;
using System.Linq;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 退出软件：依次确认正在做的任务、没有保存的草稿和下载，再关闭桌面分身和网页版云原神。
/// 关闭主窗口、托盘菜单和更新软件共用，见 Docs/design/account-first.md 第 7 节。
/// </summary>
/// <param name="games">各账号的游戏</param>
/// <param name="scheduler">运行调度，退出前停止排队</param>
/// <param name="childSession">桌面分身</param>
/// <param name="downloads">下载中心</param>
/// <param name="configs">设置</param>
public sealed class ApplicationExit(AccountGameService games, AccountRunScheduler scheduler, ChildSessionService childSession, DownloadCenterViewModel downloads,
    IConfigService configs)
{
    /// <summary>
    /// 正在确认或关闭；重复点击退出时不重复询问。
    /// </summary>
    private bool _isPending;

    /// <summary>
    /// 已经确认退出，关闭主窗口时不再询问。
    /// </summary>
    public bool IsApproved { get; private set; }

    /// <summary>
    /// 确认后退出软件；用户取消时不做任何事，选择留在后台时只隐藏主窗口。在 UI 线程上调用。
    /// </summary>
    public async Task ExitAsync()
    {
        if (_isPending || IsApproved)
        {
            return;
        }

        _isPending = true;
        try
        {
            // 1. 都确认过才开始关闭，中途取消时不留下关了一半的状态
            if (!await ConfirmGamesAsync() || !await QuestVoiceSettingsExitGuard.PrepareAsync())
            {
                return;
            }

            // 有下载正在进行时确认退出，已下载的部分保留供下次续传。
            // 配音草稿保存成功后再确认，避免保存失败却保留下载退出授权。
            if (!downloads.ConfirmExit())
            {
                return;
            }

            // 2. 都确认过了
            await ExitNowAsync();
        }
        finally
        {
            _isPending = false;
        }
    }

    /// <summary>
    /// 不再询问，保存设置、停止排队、关闭游戏后退出。对外接口在调用方确认后直接使用。在 UI 线程上调用。
    /// </summary>
    public async Task ExitNowAsync()
    {
        configs.Save();
        await scheduler.StopAsync();
        await CloseGamesAsync();
        IsApproved = true;
        Application.Current.Shutdown();
    }

    /// <summary>
    /// 说明哪些账号还有没做完的任务。
    /// </summary>
    /// <returns>没有任务时为 null</returns>
    public Task<string?> DescribeRunningAsync() => games.DescribeRunningAsync(scheduler.GetUnfinished().Select(run => run.AccountId!));

    /// <summary>
    /// 关闭桌面分身和网页版云原神，它们不会随主程序一起退出。本机的游戏保持打开。
    /// </summary>
    public async Task CloseGamesAsync()
    {
        await games.CloseAllRemoteAsync();
        if (childSession.HasActiveOwnedChildSession())
        {
            await childSession.LogoffAndHideAsync();
        }
    }

    /// <summary>
    /// 还有任务在运行，或桌面分身单独开着时询问。
    /// </summary>
    /// <returns>是否继续退出</returns>
    private async Task<bool> ConfirmGamesAsync()
    {
        var question = await DescribeRunningAsync();
        if (question is not null)
        {
            switch (await ThemedMessageBox.ChooseAsync(T("退出后，任务也会停止。"), question, T("留在后台"), T("停止并退出"), T("取消")))
            {
                case MessageBoxResult.Yes:
                    Application.Current.MainWindow?.Hide();
                    return false;
                case MessageBoxResult.No:
                    return true;
                default:
                    return false;
            }
        }

        // 没有用来玩游戏，但用户自己打开了桌面分身
        return !childSession.HasActiveOwnedChildSession() || games.HasDesktopGame
               || await ThemedMessageBox.ConfirmAsync(T("退出会注销桌面分身，其中的程序也会关闭。"), T("桌面分身还开着"), T("注销并退出"));
    }

    /// <summary>翻译界面文字。</summary>
    private static string T(string text) => I18nService.Instance.Translate(text);
}
