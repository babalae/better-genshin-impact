namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 执行记录窗口与账户窗口的入口；由视图层实现并注入，视图模型不直接创建窗口。
/// 两个窗口都是非模态窗口，各自最多打开一个，重复打开时激活已有的窗口。
/// </summary>
public interface IPuloniaWindowService
{
    /// <summary>打开账户窗口，显示所选账户的资料。</summary>
    void ShowAccounts();

    /// <summary>打开账户窗口并查看路线 CD。</summary>
    /// <param name="accountId">要查看的账户 ID；为空时保留当前选中的账户。</param>
    /// <param name="planId">计划筛选；为空表示全部计划。</param>
    void ShowRouteCooldowns(string? accountId, string? planId);

    /// <summary>打开执行记录窗口。</summary>
    /// <param name="planId">只看这个计划的记录；为空表示全部计划。</param>
    void ShowHistory(string? planId = null);

    /// <summary>把主窗口显示到最前，用于从这两个窗口跳转到主窗口中的页面。</summary>
    void ActivateMainWindow();
}
