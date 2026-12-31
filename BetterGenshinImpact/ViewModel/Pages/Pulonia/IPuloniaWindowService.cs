namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 执行记录窗口、“管理账号”窗口与触发设置窗口的入口；由视图层实现并注入，视图模型不直接创建窗口。
/// 执行记录窗口与“管理账号”窗口是非模态窗口，各自最多打开一个，重复打开时激活已有的窗口。
/// </summary>
public interface IPuloniaWindowService
{
    /// <summary>打开“管理账号”窗口，显示当前账号的资料。</summary>
    /// <param name="addAccount">是否同时新建一个账号。</param>
    void ShowAccounts(bool addAccount = false);

    /// <summary>打开“管理账号”窗口并查看路线 CD。</summary>
    /// <param name="accountId">要查看的账号 ID；为空时保留当前选中的账号。</param>
    /// <param name="planId">计划筛选；为空表示全部计划。</param>
    void ShowRouteCooldowns(string? accountId, string? planId);

    /// <summary>打开执行记录窗口。</summary>
    /// <param name="planId">只看这个计划的记录；为空表示全部计划。</param>
    void ShowHistory(string? planId = null);

    /// <summary>以模态窗口编辑一份计划的定时与快捷键，关闭后返回。</summary>
    /// <param name="triggers">已指定计划的触发配置，由调用方释放。</param>
    void ShowTriggers(PuloniaPlanTriggersViewModel triggers);

    /// <summary>把主窗口显示到最前，用于从执行记录窗口与“管理账号”窗口跳转到主窗口中的页面。</summary>
    void ActivateMainWindow();
}
