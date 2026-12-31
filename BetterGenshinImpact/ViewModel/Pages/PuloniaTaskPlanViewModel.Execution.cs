using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// “任务计划”页面的运行提交；状态查看、取消与按记录重新开始移至共用执行记录视图模型。
/// </summary>
public partial class PuloniaTaskPlanViewModel
{
    /// <summary>
    /// 计划内与全局页面复用的执行记录模型，不依赖可编辑的计划内容。
    /// </summary>
    public PuloniaTaskHistoryViewModel History { get; }

    /// <summary>
    /// 打开运行预览：按当前配置逐项预测本次执行或因路线 CD 跳过；在预览中选择“开始执行”后提交运行。
    /// </summary>
    /// <param name="document">要预览的计划；为空时使用当前计划。</param>
    [RelayCommand(CanExecute = nameof(CanRunDocument))]
    private async Task PreviewRunAsync(PuloniaTaskPlanDocumentViewModel? document)
    {
        document ??= SelectedDocument;
        if (document is null || _settingsDialogs is null || !Session.CanRunDocument(document))
            return;
        var preview = new PuloniaTaskRunPreviewViewModel(Session, document);
        if (_settingsDialogs.ShowRunPreview(preview))
            await RunPlanAsync(document);
    }

    /// <summary>
    /// 当前计划是否可以提交运行。
    /// </summary>
    public bool CanRunPlan => Session.CanRunDocument(SelectedDocument);

    /// <summary>卡片命令检查自身目标，兼容未提供参数时执行当前计划的调用。</summary>
    private bool CanRunDocument(PuloniaTaskPlanDocumentViewModel? document)
        => Session.CanRunDocument(document ?? SelectedDocument);

    /// <summary>
    /// 保存计划后为当前账号运行，并在执行记录中定位新运行；
    /// 提交时固定快照，随后编辑不会影响本次运行。页面执行入口默认不限时；手动停止与节点自身的执行策略仍然生效。
    /// </summary>
    /// <param name="document">要运行的计划；为空时使用当前计划。</param>
    [RelayCommand(CanExecute = nameof(CanRunDocument))]
    private Task RunPlanAsync(PuloniaTaskPlanDocumentViewModel? document) => RunPlanAsync(document, null, PuloniaAccountRunMode.Parallel);

    /// <summary>
    /// “开始”旁边的箭头：改为其他账号，或为多个账号运行。
    /// </summary>
    public PuloniaPlanStartViewModel StartOptions { get; }

    /// <summary>
    /// 为指定的账号运行计划。
    /// </summary>
    /// <param name="document">要运行的计划；为空时使用当前计划。</param>
    /// <param name="accounts">为哪些账号运行；为空时为当前账号。</param>
    /// <param name="mode">多个账号的先后关系。</param>
    private async Task RunPlanAsync(PuloniaTaskPlanDocumentViewModel? document, IReadOnlyList<string>? accounts, PuloniaAccountRunMode mode)
    {
        document ??= SelectedDocument;
        if (document is null || !Session.CanRunDocument(document))
            return;
        if (document.Purpose == PuloniaTaskPlanPurpose.General) SelectedDocument = document;
        if (await Session.RunPlanAsync(document, accounts: accounts, mode: mode) is { } runId)
            await History.RevealRunAsync(runId);
    }

    /// <summary>
    /// 用计划的当前内容从选中的任务开始运行，之前的任务记为跳过；分组从它的第一个任务开始。
    /// </summary>
    /// <param name="node">起始任务或分组。</param>
    [RelayCommand]
    private async Task RunFromTaskAsync(PuloniaTaskNodeViewModel? node)
    {
        if (node is null or { IsRoot: true } || !Session.CanRunDocument(node.Document)
            || PuloniaTaskBuilder.FindTaskAddress(node.Document.Plan, node.Id) is not { } address)
            return;
        if (await Session.RunPlanAsync(node.Document, address) is { } runId)
            await History.RevealRunAsync(runId);
    }
}
