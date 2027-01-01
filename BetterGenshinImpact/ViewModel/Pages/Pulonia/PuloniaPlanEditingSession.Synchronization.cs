using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 计划和战斗队伍在编辑会话之外（AI 助手、对外接口）被修改后，更新已打开的文档。
/// 会话自己的保存也会收到通知，按修订号识别后忽略。
/// </summary>
public partial class PuloniaPlanEditingSession
{
    /// <summary>已保存或删除、还没有与文档核对的计划：ID 和保存后的修订号，删除时为 null。</summary>
    private readonly ConcurrentQueue<(string PlanId, long? Revision)> _changedPlans = new();

    /// <summary>开始关注存储的变化；通知来自任意线程，核对始终在 UI 线程进行。</summary>
    private void WatchStore()
    {
        var plans = new PuloniaCoalescedRefresh(SynchronizePlansAsync);
        _store.PlanChanged += (id, revision) =>
        {
            _changedPlans.Enqueue((id, revision));
            plans.Request();
        };
        var teams = new PuloniaCoalescedRefresh(SynchronizeCombatTeamsAsync);
        _store.CombatTeamsChanged += teams.Request;
    }

    /// <summary>依次核对有变化的计划；还没有加载过时不用处理，首次加载会读到最新内容。</summary>
    internal async Task SynchronizePlansAsync()
    {
        while (_changedPlans.TryDequeue(out var change))
        {
            if (!IsInitialized)
                continue;
            try
            {
                await SynchronizePlanAsync(change.PlanId, change.Revision);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ReportStatus("计划已在别处修改，但重新读取失败：" + ex.Message);
            }
        }
    }

    /// <summary>
    /// 让一个计划的文档与磁盘一致。文档有未保存的修改时不覆盖，保存时会提示已在别处修改，由用户决定。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="revision">保存后的修订号；删除时为 null。</param>
    private async Task SynchronizePlanAsync(string planId, long? revision)
    {
        // 1. 在别处新建的计划加入列表
        if (AllDocuments.FirstOrDefault(item => item.Id == planId) is not { } document)
        {
            if (revision is not null && await _store.LoadPlanAsync(planId) is { } created && AllDocuments.All(item => item.Id != planId))
                AddDocument(new PuloniaTaskPlanDocumentViewModel(created, Clipboard, isNew: false));
            return;
        }

        // 2. 等会话自己的保存和删除完成，修订号相同说明就是它写入的
        await WaitForDialogsAsync();
        await document.SaveGate.WaitAsync();
        try
        {
            if (document.IsDeleted || document.Revision == revision)
                return;
            var plan = await _store.LoadPlanAsync(planId);
            if (document.IsDirty || plan?.Revision == document.Revision)
                return;

            // 3. 替换内容；已经删除的移出列表
            if (plan is null)
            {
                document.IsDeleted = true;
                DetachDocument(document);
                return;
            }
            document.ReplaceFromDisk(plan);
            ScheduleCooldownRefresh();
        }
        finally
        {
            document.SaveGate.Release();
        }
    }

    /// <summary>重新读取战斗队伍；会话自己的保存修订号相同，不重复刷新。</summary>
    private async Task SynchronizeCombatTeamsAsync()
    {
        if (CombatTeams is not null && (await _store.LoadCombatTeamsAsync()).Revision != CombatTeams?.Revision)
            await ReloadCombatTeamsAsync();
    }

    /// <summary>对话框可能正在编辑计划中的某个任务，等它关闭并写入修改后再替换计划。</summary>
    private static async Task WaitForDialogsAsync()
    {
        while (ComponentDispatcher.IsThreadModal)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler onLeave = (_, _) => closed.TrySetResult();
            ComponentDispatcher.LeaveThreadModal += onLeave;
            await closed.Task;
            ComponentDispatcher.LeaveThreadModal -= onLeave;
            // 打开对话框的代码在它关闭后同步写入修改，让它先执行完
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }
}
