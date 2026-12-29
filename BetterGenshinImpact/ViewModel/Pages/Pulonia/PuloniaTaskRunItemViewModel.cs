using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 把不可变 Pulonia 运行状态整理为页面可直接展示的只读条目。
/// 列表只展示计划、时间与结果；各任务的结果在选中后按需生成。内部标识和原始数据不在界面展示，需要时打开记录文件查看。
/// </summary>
public sealed class PuloniaTaskRunItemViewModel : ObservableObject
{
    /// <summary>
    /// 只在选中详情时解析原快照，避免刷新列表时反复展开全部历史；解析失败时为空。
    /// </summary>
    private readonly Lazy<PuloniaTaskSnapshot?> _snapshot;

    /// <summary>
    /// 快照中按稳定地址索引的全部节点，供节点详情、当前任务和起始任务查找名称。
    /// </summary>
    private readonly Lazy<IReadOnlyDictionary<string, PuloniaTaskPreparedTask>> _snapshotTasks;

    /// <summary>
    /// 只在选中详情时生成的节点详情，不含未启用的节点。
    /// </summary>
    private readonly Lazy<IReadOnlyList<PuloniaTaskNodeResultViewModel>> _nodeDetails;

    /// <summary>
    /// 执行器注册的任务类型显示名称。
    /// </summary>
    private readonly IReadOnlyDictionary<string, string>? _typeNames;

    /// <summary>
    /// 账号 ID → 当前名称，用于显示运行账号；为空时退回快照中的账号资料或账号 ID。
    /// </summary>
    private readonly IReadOnlyDictionary<string, string>? _accountNames;

    /// <summary>
    /// 最新的不可变运行状态。
    /// </summary>
    public PuloniaTaskRunView Run { get; }

    /// <summary>
    /// 运行 ID；选择和取消都按此身份定位。
    /// </summary>
    public string RunId => Run.RunId;

    /// <summary>
    /// 计划名称。
    /// </summary>
    public string PlanName => Run.PlanName;

    /// <summary>
    /// 当前状态的中文显示文本；主实例下发的运行在连接断开期间显示“连接断开，状态未知”（统筹设计 6.3）。
    /// </summary>
    public string StatusText => PuloniaTaskHistoryText.Status(Run.Status);

    /// <summary>
    /// 状态的语义分类键，供列表与详情按类别着色：running=进行中、success=成功、failed=失败、attention=需关注，其余显示为中性灰。
    /// 归类规则由 <see cref="PuloniaTaskRunClassifier.Categorize"/> 决定，这里只转换为视图触发器使用的键。
    /// </summary>
    public string StatusKind => PuloniaTaskHistoryText.CategoryKey(PuloniaTaskRunClassifier.Categorize(Run.Status));

    /// <summary>
    /// 状态图标；排队显示时钟，已停止或已过期显示减号圆圈。
    /// </summary>
    public SymbolRegular StatusIcon => PuloniaTaskHistoryText.CategoryIcon(
        PuloniaTaskRunClassifier.Categorize(Run.Status),
        Run.Status == PuloniaTaskRunStatus.Queued ? SymbolRegular.Clock24 : SymbolRegular.SubtractCircle24);

    /// <summary>
    /// 列表中的短时间：已开始的运行取开始时间，排队中取提交时间。
    /// </summary>
    public string TimeText => PuloniaTaskHistoryText.ShortTime(Run.StartedAt ?? Run.SubmittedAt);

    /// <summary>
    /// 当前状态摘要或最终原因。
    /// </summary>
    public string Message => Run.Message;

    /// <summary>
    /// 详情头部显示的说明：运行中为当前任务，结束后为失败或停止原因；成功结束时状态已说明一切，不重复“计划运行完成”。
    /// </summary>
    public string? DetailMessage => Run.Status == PuloniaTaskRunStatus.Succeeded || string.IsNullOrWhiteSpace(Run.Message)
        ? null
        : Run.Message;

    /// <summary>
    /// 已完成的节点尝试结果。
    /// </summary>
    public IReadOnlyList<PuloniaTaskNodeResult> NodeResults => Run.NodeResults;

    /// <summary>
    /// 节点尝试详情，不含因自身或父组关闭而未执行的任务；按执行顺序排列，重试的每次尝试各占一行。
    /// </summary>
    public IReadOnlyList<PuloniaTaskNodeResultViewModel> NodeDetails => _nodeDetails.Value;

    /// <summary>
    /// 未启用而没有列出的任务数。
    /// </summary>
    public int DisabledTaskCount => NodeResults.Count(IsDisabled);

    /// <summary>
    /// 任务列表标题右侧的说明；没有未启用任务时为空。
    /// </summary>
    public string? DisabledTaskText => DisabledTaskCount > 0 ? string.Format(I18nService.Instance.Translate("另有 {0} 项任务未启用"), DisabledTaskCount) : null;

    /// <summary>
    /// 列表中的一行结果：状态，加上最值得注意的一项——失败数、待核对数或用时，例如“已失败 · 1 项失败”“已完成 · 用时 48 分 2 秒”。
    /// </summary>
    public string ResultText
    {
        get
        {
            var parts = new List<string> { StatusText };
            if (!IsActive)
            {
                var statuses = FinalResults().Select(PuloniaTaskHistoryText.AttemptStatus).ToArray();
                var failed = statuses.Count(status => status.Category == PuloniaTaskRunStatusCategory.Failed);
                var attention = statuses.Count(status => status.Category == PuloniaTaskRunStatusCategory.Attention);
                if (failed > 0)
                    parts.Add(string.Format(I18nService.Instance.Translate("{0} 项失败"), failed));
                if (attention > 0)
                    parts.Add(string.Format(I18nService.Instance.Translate("{0} 项待核对"), attention));
                if (parts.Count == 1 && Run is { StartedAt: { } started, FinishedAt: { } finished })
                    parts.Add(I18nService.Instance.Translate("用时 ") + PuloniaTaskHistoryText.Duration(finished - started));
            }
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// 本次运行识别到的全部获得物，同名合并数量，例如“共获得 原石 ×60、大英雄的经验 ×12”；没有识别到时为空。
    /// </summary>
    public string? GainText => PuloniaTaskHistoryText.Gains(I18nService.Instance.Translate("共获得 "), NodeResults.SelectMany(PuloniaTaskResultInterpreter.ReadGains));

    /// <summary>
    /// 结果摘要：按每个任务最后一次尝试归类计数，重试不会被重复计为不同任务，例如“成功 5 · 失败 1 · 重试 2 次”。
    /// </summary>
    public string? SummaryText
    {
        get
        {
            var finals = FinalResults();
            if (finals.Count == 0)
                return null;
            var parts = finals
                .GroupBy(item => PuloniaTaskHistoryText.AttemptStatus(item).Bucket)
                .OrderBy(group => Array.IndexOf(PuloniaTaskHistoryText.BucketOrder, group.Key) is var index and >= 0 ? index : int.MaxValue)
                .Select(group =>
                {
                    // 分类仍按原始键汇总，只有路线冷却的汇总名与行内状态不同。
                    var label = group.Key == "路线 CD 跳过"
                        ? I18nService.Instance.Translate("路线 CD 跳过")
                        : I18nService.Instance.Translate(group.Key);
                    return $"{label} {group.Count()}";
                })
                .ToList();
            // 只有实际执行过的尝试才算重试；跳过的结果没有尝试次数
            var retries = NodeResults.Count(item => item.Attempt > 1);
            if (retries > 0)
                parts.Add(string.Format(I18nService.Instance.Translate("重试 {0} 次"), retries));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// 详情头部的副标题：开始时间、用时、触发方式、执行范围，以及多账号时的账号和不在本机执行时的地方。
    /// </summary>
    public string SubtitleText
    {
        get
        {
            // 1. 时间：开始前只有提交时间
            var parts = new List<string>();
            if (Run.StartedAt is { } started)
            {
                parts.Add(PuloniaTaskHistoryText.ShortTime(started) + I18nService.Instance.Translate(" 开始"));
                if (Run.FinishedAt is { } finished)
                    parts.Add(I18nService.Instance.Translate("用时 ") + PuloniaTaskHistoryText.Duration(finished - started));
            }
            else
                parts.Add(PuloniaTaskHistoryText.ShortTime(Run.SubmittedAt) + I18nService.Instance.Translate(" 提交"));
            parts.Add(PuloniaTaskHistoryText.Source(Run.Source));
            // 2. 只执行了计划的一部分时说明范围
            if (Run.TargetTaskId is { } target)
                parts.Add(string.Format(I18nService.Instance.Translate("只执行“{0}”"), FindTaskName(task => task.TaskId == target || task.SourceTaskId == target) ?? I18nService.Instance.Translate("部分任务")));
            if (Run.StartTaskAddress is { } start)
                parts.Add(string.Format(I18nService.Instance.Translate("从“{0}”开始"), (_snapshotTasks.Value.TryGetValue(start, out var task) ? task.Name : I18nService.Instance.Translate("中间的任务"))));
            // 3. 为谁、在哪里执行
            if (AccountText is { } account)
                parts.Add(account);
            if (Run.Instance != PuloniaInstanceKey.Primary)
                parts.Add(InstanceText);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// 存在需要人工核对的结果（已执行未确认、部分完成或待处理）时显示提示。
    /// </summary>
    public bool NeedsVerification => PuloniaTaskRunClassifier.HasUncertainAttempt(NodeResults);

    /// <summary>
    /// 列表中的账号说明：运行账号的名称；还没有确定运行账号，或目录只有一个账号时为空，不打扰只有一个账号的用户。
    /// </summary>
    public string? AccountText => Run.AccountId is { } accountId && _accountNames is { Count: > 1 } ? GetAccountName(accountId) : null;

    /// <summary>
    /// 运行是否仍未结束（排队、运行中或停止中）；未结束时详情显示“停止”按钮，能否点击见 <see cref="CanCancel"/>。
    /// </summary>
    public bool IsActive => PuloniaTaskRunClassifier.IsActive(Run.Status);

    /// <summary>
    /// 当前状态是否仍可取消；执行它的游戏没有连接时不可停止。
    /// </summary>
    public bool CanCancel => IsActive && _canStop;

    /// <summary>
    /// “停止”按钮的说明；不可停止时说明原因。
    /// </summary>
    public string StopToolTip => _canStop
        ? I18nService.Instance.Translate("停止这次运行")
        : string.Format(I18nService.Instance.Translate("{0}现在没有连接，无法停止"), InstanceText);

    /// <summary>
    /// 当前条目是否已经写入不可变历史。
    /// </summary>
    public bool IsHistorical => Run.IsHistorical;

    /// <summary>
    /// 在哪里执行：本机、桌面分身或云原神。
    /// </summary>
    public string InstanceText => PuloniaInstanceKey.Describe(Run.Instance);

    /// <summary>
    /// 执行它的进程正连接着，能够停止它。
    /// </summary>
    private readonly bool _canStop;

    /// <summary>
    /// 建立页面运行条目。
    /// </summary>
    /// <param name="run">运行状态。</param>
    /// <param name="typeNames">任务类型显示名称。</param>
    /// <param name="accountNames">账号 ID → 名称；为空时只用快照中的账号资料或账号 ID 显示。</param>
    /// <param name="canStop">未结束时能否停止：执行它的进程正连接着。</param>
    public PuloniaTaskRunItemViewModel(PuloniaTaskRunView run,
        IReadOnlyDictionary<string, string>? typeNames = null, IReadOnlyDictionary<string, string>? accountNames = null,
        bool canStop = true)
    {
        Run = run;
        _typeNames = typeNames;
        _accountNames = accountNames;
        _canStop = canStop;
        _snapshot = new Lazy<PuloniaTaskSnapshot?>(ReadSnapshot);
        _snapshotTasks = new Lazy<IReadOnlyDictionary<string, PuloniaTaskPreparedTask>>(IndexSnapshotTasks);
        _nodeDetails = new Lazy<IReadOnlyList<PuloniaTaskNodeResultViewModel>>(CreateNodeDetails);
    }

    /// <summary>
    /// 节点是否因自身或父组关闭而未执行。
    /// </summary>
    private static bool IsDisabled(PuloniaTaskNodeResult result) => result.ReasonCode == PuloniaTaskRunClassifier.DisabledReason;

    /// <summary>
    /// 每个任务最后一次尝试的结果，不含未启用的任务；重试不重复计为不同任务。
    /// </summary>
    private IReadOnlyList<PuloniaTaskNodeResult> FinalResults() => NodeResults.Where(item => !IsDisabled(item))
        .GroupBy(item => item.TaskAddress, StringComparer.Ordinal).Select(group => group.Last()).ToArray();

    /// <summary>
    /// 运行账号的显示名称：优先使用账号目录中的当前名称，其次是快照固定的账号资料，最后显示账号 ID。
    /// </summary>
    /// <param name="accountId">运行账号 ID。</param>
    private string GetAccountName(string accountId)
    {
        if (_accountNames?.TryGetValue(accountId, out var name) == true)
            return name;
        try
        {
            if (_snapshot.Value?.GenshinAccountJson is { } json
                && PuloniaTaskJson.Read<PuloniaGenshinAccountProfile>(json) is { } account && account.Id == accountId)
                return account.Name;
        }
        catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or PuloniaTaskValidationException)
        {
            // 账号资料无法读取时显示账号 ID，不影响其他运行信息。
        }
        return I18nService.Instance.Translate("账号 ") + accountId;
    }

    /// <summary>
    /// 在快照中按条件查找第一个节点的名称；快照不可读时为空。
    /// </summary>
    private string? FindTaskName(Func<PuloniaTaskPreparedTask, bool> predicate)
        => _snapshotTasks.Value.Values.FirstOrDefault(predicate)?.Name;

    /// <summary>
    /// 读取当次快照；旧快照或解析失败只影响设置与名称显示，不据当前编辑内容补造历史参数。
    /// </summary>
    private PuloniaTaskSnapshot? ReadSnapshot()
    {
        try
        {
            return PuloniaTaskJson.FindSnapshot(Run);
        }
        catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or PuloniaTaskValidationException)
        {
            return null;
        }
    }

    /// <summary>
    /// 按稳定地址索引完整展开快照，重名节点和重试不会互相覆盖参数。
    /// </summary>
    private IReadOnlyDictionary<string, PuloniaTaskPreparedTask> IndexSnapshotTasks()
    {
        var tasks = new Dictionary<string, PuloniaTaskPreparedTask>(StringComparer.Ordinal);
        if (_snapshot.Value is { } snapshot)
            AddSnapshotTasks(snapshot.RootTask, tasks);
        return tasks;
    }

    /// <summary>
    /// 把节点结果与当次快照匹配；快照解析失败不会让已保存的执行结果失去查看入口。
    /// </summary>
    private IReadOnlyList<PuloniaTaskNodeResultViewModel> CreateNodeDetails()
        => NodeResults.Where(result => !IsDisabled(result)).Select(result => new PuloniaTaskNodeResultViewModel(result,
            _snapshotTasks.Value.GetValueOrDefault(result.TaskAddress),
            result.TaskType == "genshin.account.prepare" ? I18nService.Instance.Translate("切换账号") : _typeNames?.GetValueOrDefault(result.TaskType) ?? result.TaskType,
            Run.IsHistorical)).ToArray();

    /// <summary>
    /// 递归登记快照节点。
    /// </summary>
    private static void AddSnapshotTasks(PuloniaTaskPreparedTask task, Dictionary<string, PuloniaTaskPreparedTask> tasks)
    {
        tasks[task.TaskAddress] = task;
        foreach (var child in task.Children)
            AddSnapshotTasks(child, tasks);
    }
}
