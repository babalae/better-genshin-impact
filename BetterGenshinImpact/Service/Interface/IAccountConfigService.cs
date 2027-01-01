using System;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;

namespace BetterGenshinImpact.Service.Interface;

/// <summary>
/// 各账号设置的切换、复制与运行占用。界面不直接使用，统一经过账号切换的服务
/// </summary>
public interface IAccountConfigService
{
    /// <summary>
    /// 当前账号的 ID
    /// </summary>
    string CurrentAccountId { get; }

    /// <summary>
    /// 界面使用的配置换到另一份账号设置后触发：切换了账号，或当前账号的设置被整份替换；在 UI 线程上触发
    /// </summary>
    event Action? CurrentAccountChanged;

    /// <summary>
    /// 软件设置或某个账号的设置有新内容落盘；在写盘的线程上触发
    /// </summary>
    event Action? Saved;

    /// <summary>
    /// 取得软件设置和指定账号的设置组成的视图，不切换当前账号；修改后照常保存。
    /// 始终是这个账号的设置：窗口之后换成别的账号，或这个账号的设置被整份替换，都不影响已经取得的视图
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    AllConfig GetFor(string accountId);

    /// <summary>
    /// 从文件重新读取软件设置和当前账号的设置，把变化的项写进正在使用的对象，因此界面绑定和监听都不受影响。
    /// 后台进程只读取设置，主程序保存后由它调用
    /// </summary>
    Task ReloadAsync();

    /// <summary>
    /// 切换当前账号；没有任务在运行、本机游戏也没有打开时，触发器使用的设置随之切换
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    void SelectAccount(string accountId);

    /// <summary>
    /// 账号还没有设置文件时，复制当前账号的设置；已经有时不做任何事
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    void EnsureAccount(string accountId);

    /// <summary>
    /// 开始一次运行：运行期间触发器和任务固定使用一个账号的设置，不随当前账号切换；全部运行结束后回到本机游戏所属的账号
    /// </summary>
    /// <param name="accountId">为哪个账号运行；为空时沿用现在使用的账号</param>
    /// <returns>运行结束时释放</returns>
    IDisposable UseForRun(string? accountId = null);

    /// <summary>
    /// 没有任务时，触发器使用哪个账号的设置。窗口在看别的账号时，本机的游戏仍使用自己账号的设置
    /// </summary>
    /// <param name="accountId">本机的游戏所属的账号；没有打开时为 null，跟随当前账号</param>
    void SetGameAccount(string? accountId);

    /// <summary>
    /// 用一个账号的全部设置覆盖另一个账号，覆盖前另存一份
    /// </summary>
    /// <param name="sourceId">来源账号</param>
    /// <param name="targetId">被覆盖的账号</param>
    void CopyAccount(string sourceId, string targetId);

    /// <summary>
    /// 账号资料中的服务器时区变化后更新已读取的设置
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="utcOffset">服务器相对 UTC 的偏移</param>
    void SetServerTimeZone(string accountId, TimeSpan utcOffset);

    /// <summary>
    /// 账号删除后不再保存它的设置，避免重新建出文件
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    void ForgetAccount(string accountId);
}
