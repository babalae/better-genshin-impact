using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Games;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 任务计划页与新一条龙页共用的单例编辑会话：持有全部计划文档，负责加载、自动保存、计划增删与导入、
/// 仓库同步和运行提交。页面选择、菜单和弹窗输入留在各自的页面视图模型。
/// </summary>
public partial class PuloniaPlanEditingSession : ObservableObject
{
    /// <summary>
    /// 连续编辑完成后等待写盘的时间，避免快速勾选或拖拽产生无意义的中间修订。
    /// </summary>
    private const int AutoSaveDelayMilliseconds = 350;

    /// <summary>
    /// 计划与编辑器元数据的文件存储服务。
    /// </summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>
    /// 每个计划当前等待执行的自动保存延迟，用于合并短时间内的连续操作。
    /// </summary>
    private readonly Dictionary<PuloniaTaskPlanDocumentViewModel, CancellationTokenSource> _autoSaveDelays = [];

    /// <summary>
    /// 首次加载任务；两个页面的进入入口复用同一次加载，失败后下次进入重新读取。
    /// </summary>
    private Task? _initialization;

    /// <summary>
    /// 会话是否正在执行文件读写或批量操作；两个页面共用，期间禁止其他整份计划操作。
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// 是否已经成功完成首次加载；失败时不得创建并覆盖尚未加载的配置。
    /// </summary>
    [ObservableProperty]
    private bool _isInitialized;

    /// <summary>
    /// 跨计划复制使用的进程内剪贴板。
    /// </summary>
    public PuloniaTaskClipboardService Clipboard { get; }

    /// <summary>
    /// 统一的任务提交、状态查询和取消服务。
    /// </summary>
    public IPuloniaTaskService TaskService { get; }

    /// <summary>
    /// 任务创建弹窗与仓库同步使用的资源索引。
    /// </summary>
    public PuloniaTaskResourceCatalog ResourceCatalog { get; }

    /// <summary>
    /// 各账号的游戏：为账号运行计划、停止运行；测试直接构造时为空，只在本进程运行。
    /// </summary>
    public AccountGameActions? Games { get; }

    /// <summary>
    /// 账号目录与账号进度（完成记录）的应用服务；路线 CD 标记、总览与清除记录都经过它。
    /// </summary>
    public IPuloniaAccountService AccountService { get; }

    /// <summary>
    /// 普通任务计划，任务计划页的列表直接绑定此集合。
    /// </summary>
    public ObservableCollection<PuloniaTaskPlanDocumentViewModel> Documents { get; } = [];

    /// <summary>
    /// 仅属于一条龙入口的配置，与普通任务计划列表分开。
    /// </summary>
    public ObservableCollection<PuloniaTaskPlanDocumentViewModel> OneDragonDocuments { get; } = [];

    /// <summary>
    /// 全部计划文档，用于保存、引用校验和仓库同步。
    /// </summary>
    internal IEnumerable<PuloniaTaskPlanDocumentViewModel> AllDocuments => Documents.Concat(OneDragonDocuments);

    /// <summary>
    /// 其他界面（例如“管理账号”窗口中“定时会为它运行的计划”）请求打开的计划 ID；任务计划页或新一条龙页进入时取走并选中。
    /// 会话是单例，请求只保留最后一次。
    /// </summary>
    private string? _pendingOpenPlanId;

    /// <summary>有新的打开计划请求；正在显示的计划页面据此立即选中，此时导航不会让页面重新进入。</summary>
    internal event EventHandler? OpenPlanRequested;

    /// <summary>记下要打开的计划，调用方随后导航到对应页面。</summary>
    /// <param name="planId">计划 ID</param>
    internal void RequestOpenPlan(string planId)
    {
        _pendingOpenPlanId = planId;
        OpenPlanRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 取走打开计划的请求：请求的计划在 <paramref name="documents"/> 中时返回它并清除请求，否则保留请求（属于另一个页面）。
    /// </summary>
    /// <param name="documents">调用页面显示的计划集合</param>
    /// <returns>要选中的计划；没有属于本页的请求时为 null</returns>
    internal PuloniaTaskPlanDocumentViewModel? TakeOpenPlanRequest(IEnumerable<PuloniaTaskPlanDocumentViewModel> documents)
    {
        if (_pendingOpenPlanId is not { } planId || documents.FirstOrDefault(document => document.Id == planId) is not { } target)
            return null;
        _pendingOpenPlanId = null;
        return target;
    }

    /// <summary>
    /// 最近一次加载的结果说明，供首次进入的页面显示。
    /// </summary>
    public string? LoadMessage { get; private set; }

    /// <summary>
    /// 会话操作的结果或进度说明；页面自行决定是否显示。
    /// </summary>
    public event EventHandler<string>? StatusReported;

    /// <summary>
    /// 任一会话内文档的内容、选择或保存状态变化；sender 为发生变化的文档。
    /// </summary>
    public event EventHandler? DocumentChanged;

    /// <summary>
    /// 建立编辑会话；构造过程不读写文件。
    /// </summary>
    /// <param name="store">计划与预设存储。</param>
    /// <param name="clipboard">跨计划剪贴板。</param>
    /// <param name="taskService">任务服务。</param>
    /// <param name="resourceCatalog">资源索引。</param>
    /// <param name="accountService">账号目录与账号进度；为空时按主实例使用同一存储建立（测试用）。</param>
    /// <param name="games">各账号的游戏；为空时只在本进程运行（测试用）。</param>
    public PuloniaPlanEditingSession(PuloniaTaskStore store, PuloniaTaskClipboardService clipboard,
        IPuloniaTaskService taskService, PuloniaTaskResourceCatalog resourceCatalog,
        IPuloniaAccountService? accountService = null, AccountGameActions? games = null)
    {
        _store = store;
        Clipboard = clipboard;
        TaskService = taskService;
        ResourceCatalog = resourceCatalog;
        Games = games;
        AccountService = accountService
                         ?? new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        AccountService.CurrentAccountChanged += OnCurrentAccountChanged;
        _repositoryManagementService = new PuloniaRepositoryManagementService(resourceCatalog.Repositories);
        WatchStore();
    }

    /// <summary>
    /// 首次加载计划、预设与展开状态；加载中或已成功时复用同一个任务，失败后允许重新加载。
    /// </summary>
    public Task InitializeAsync()
    {
        if (_initialization is { IsCompleted: true } && !IsInitialized)
            _initialization = null;
        return _initialization ??= InitializeCoreAsync();
    }

    /// <summary>
    /// 读取全部文档；空存储会建立一个等待自动保存的新普通计划。
    /// </summary>
    private async Task InitializeCoreAsync()
    {
        IsBusy = true;
        try
        {
            // 1. 读取战斗队伍、计划和编辑器展开状态；损坏的计划文件被跳过并提示，文件保留在磁盘上
            var combatTeamFailure = await ReloadCombatTeamsAsync();
            var plans = await _store.ListPlansWithFailuresAsync();
            var viewState = await LoadViewStateAsync();
            SelectedOneDragonId = viewState.SelectedOneDragonId;

            // 2. 按用途建立文档；首次使用时补一份普通计划
            Documents.Clear();
            OneDragonDocuments.Clear();
            foreach (var plan in plans.Items)
            {
                viewState.CollapsedTaskIds.TryGetValue(plan.Id, out var collapsed);
                AddDocument(new PuloniaTaskPlanDocumentViewModel(plan, Clipboard, isNew: false, collapsed));
            }
            IsInitialized = true;
            if (Documents.Count == 0)
                CreatePlanDocument("我的任务计划");
            var failureNotice = plans.Failures.Count == 0 ? null
                : $"有 {plans.Failures.Count} 个计划文件无法读取，已跳过（文件未删除）：" + string.Join("；", plans.Failures.Select(item => item.ToString()));
            if (combatTeamFailure is not null)
                failureNotice = failureNotice is null ? combatTeamFailure : failureNotice + "\n" + combatTeamFailure;
            LoadMessage = string.Join("\n", new[] { TaskService.RecoveryNotice, failureNotice }.OfType<string>()) is { Length: > 0 } notice
                ? notice
                : $"已加载 {Documents.Count} 个计划。";
            if (failureNotice is not null)
            {
                ReportStatus(failureNotice);
                await ThemedMessageBox.WarningAsync(failureNotice, I18nService.Instance.Translate("部分任务计划无法读取"));
            }
        }
        catch (Exception ex)
        {
            LoadMessage = "加载失败：" + ex.Message;
            ReportStatus(LoadMessage);
            await ThemedMessageBox.ErrorAsync(LoadMessage, I18nService.Instance.Translate("无法加载任务计划"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 报告会话操作的结果或进度。
    /// </summary>
    /// <param name="message">面向用户的说明。</param>
    internal void ReportStatus(string message) => StatusReported?.Invoke(this, message);

    /// <summary>
    /// 读取已保存的账号目录（首次使用时建立“我的账号”），供页面选择为谁运行。
    /// </summary>
    /// <returns>账号目录的独立副本。</returns>
    internal Task<PuloniaGenshinAccountSettings> LoadAccountDirectoryAsync() => _store.LoadAccountSettingsAsync();

    /// <summary>
    /// 新建带根分组的普通计划并加入自动保存队列。
    /// </summary>
    /// <param name="name">计划名称。</param>
    /// <returns>新建的计划文档。</returns>
    internal PuloniaTaskPlanDocumentViewModel CreatePlanDocument(string name)
    {
        var plan = new PuloniaTaskPlan
        {
            Name = name,
            RootTask = new PuloniaTask { Name = name, TaskType = "group" }
        };
        var document = new PuloniaTaskPlanDocumentViewModel(plan, Clipboard, isNew: true);
        AddDocument(document);
        ScheduleAutoSave(document);
        return document;
    }

    /// <summary>创建一份独立的一条龙计划，默认节点各自拥有稳定 ID。</summary>
    /// <param name="name">配置名称。</param>
    /// <returns>新建的一条龙配置。</returns>
    internal PuloniaTaskPlanDocumentViewModel CreateOneDragonConfiguration(string name)
    {
        var document = new PuloniaTaskPlanDocumentViewModel(
            PuloniaOneDragonDefaults.CreatePlan(name, TaskService.Definitions), Clipboard, isNew: true);
        AddDocument(document);
        ScheduleAutoSave(document);
        return document;
    }

    /// <summary>
    /// 把文档加入会话并订阅其编辑状态变化。
    /// </summary>
    /// <param name="document">计划文档。</param>
    private void AddDocument(PuloniaTaskPlanDocumentViewModel document)
    {
        document.SetDefinitions(TaskService.Definitions);
        document.SetCombatTeams(CombatTeams);
        if (document.Purpose == PuloniaTaskPlanPurpose.OneDragon) OneDragonDocuments.Add(document);
        else Documents.Add(document);
        document.Changed += OnDocumentChanged;
        document.ContentChanged += OnDocumentContentChanged;
        document.ViewStateChanged += OnDocumentViewStateChanged;
    }

    /// <summary>
    /// 解除文档事件订阅，只在文件删除成功后调用。
    /// </summary>
    /// <param name="document">已删除的计划文档。</param>
    private void DetachDocument(PuloniaTaskPlanDocumentViewModel document)
    {
        document.Changed -= OnDocumentChanged;
        document.ContentChanged -= OnDocumentContentChanged;
        document.ViewStateChanged -= OnDocumentViewStateChanged;
        Documents.Remove(document);
        OneDragonDocuments.Remove(document);
    }

    /// <summary>
    /// 文档变化时转发给页面刷新命令和触发器列表。
    /// </summary>
    private void OnDocumentChanged(object? sender, EventArgs e) => DocumentChanged?.Invoke(sender, e);

    /// <summary>
    /// 计划内容变化后安排自动保存；保存失败后等待下一次真实编辑再重试。
    /// </summary>
    private void OnDocumentContentChanged(object? sender, EventArgs e)
    {
        // 结构或共享设置变化可能改变路线 CD 规则，防抖后重新计算任务树标记。
        ScheduleCooldownRefresh();
        if (sender is PuloniaTaskPlanDocumentViewModel { IsDirty: true, LastSaveError: null } document)
            ScheduleAutoSave(document);
    }

    /// <summary>
    /// 重新安排指定计划的自动保存；短时间内的连续操作只保留最后一个延迟任务。
    /// </summary>
    /// <param name="document">计划文档。</param>
    internal void ScheduleAutoSave(PuloniaTaskPlanDocumentViewModel document)
    {
        if (!AllDocuments.Contains(document) || document.IsDeleted
            || !document.IsDirty || document.LastSaveError is not null)
            return;

        CancelPendingAutoSave(document);
        var cancellation = new CancellationTokenSource();
        _autoSaveDelays[document] = cancellation;
        _ = AutoSaveAfterDelayAsync(document, cancellation);
    }

    /// <summary>
    /// 等待防抖时间后保存计划；取消只终止尚未开始的延迟，不中断原子文件替换。
    /// </summary>
    private async Task AutoSaveAfterDelayAsync(PuloniaTaskPlanDocumentViewModel document,
        CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(AutoSaveDelayMilliseconds, cancellation.Token);
            if (AllDocuments.Contains(document) && document.IsDirty)
                await SaveDocumentAsync(document);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 新操作已重新安排保存，本次延迟正常结束。
        }
        finally
        {
            if (_autoSaveDelays.TryGetValue(document, out var current)
                && ReferenceEquals(current, cancellation))
                _autoSaveDelays.Remove(document);
            cancellation.Dispose();
        }
    }

    /// <summary>
    /// 取消指定计划尚处于防抖等待中的自动保存。
    /// </summary>
    private void CancelPendingAutoSave(PuloniaTaskPlanDocumentViewModel document)
    {
        if (_autoSaveDelays.Remove(document, out var cancellation))
            cancellation.Cancel();
    }

    /// <summary>
    /// 保存指定计划文档；自动保存、建立引用前的立即提交和运行前保存共用此串行入口。
    /// 同一文档的保存经文档自带的保存门排队，删除后排队中的保存直接退出。
    /// </summary>
    /// <param name="document">计划文档。</param>
    /// <returns>已保存或无需保存时返回 true。</returns>
    internal async Task<bool> SaveDocumentAsync(PuloniaTaskPlanDocumentViewModel document)
    {
        if (document.IsDeleted)
            return false;
        CancelPendingAutoSave(document);
        await document.SaveGate.WaitAsync();
        try
        {
            // 删除可能在本次等待保存门期间完成，必须在实际写盘前再次检查。
            if (document.IsDeleted)
                return false;
            if (!document.IsDirty)
                return true;

            // Store 会在首次让出线程前复制当前模型；保存期间发生的新编辑仍留在内存，并在本次完成后再次保存。
            var saved = await _store.SavePlanAsync(document.Plan);
            document.AcceptAutoSaved(saved);
            if (saved.Revision == 1)
                _ = PersistPlanOrderAsync();
            return true;
        }
        catch (Exception ex)
        {
            document.SetSaveError(ex.Message);
            var message = $"“{document.Name}”保存失败，修改仍保留在当前页面：{ex.Message}";
            ReportStatus(message);
            await ThemedMessageBox.ErrorAsync(message, I18nService.Instance.Translate("任务计划保存失败"));
            return false;
        }
        finally
        {
            document.SaveGate.Release();
        }
    }

    /// <summary>
    /// 用户明确确认后，从磁盘重新读取计划并丢弃其内存草稿。
    /// </summary>
    /// <param name="document">计划文档。</param>
    internal async Task ReloadDocumentAsync(PuloniaTaskPlanDocumentViewModel document)
    {
        if (document.IsDeleted || IsBusy)
            return;
        if (document.IsDirty)
        {
            var result = await ThemedMessageBox.ShowAsync(
                I18nService.Instance.Translate("重新加载会丢弃当前计划尚未保存的编辑，是否继续？"),
                I18nService.Instance.Translate("重新加载任务计划"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning,
                MessageBoxResult.No);
            if (result != MessageBoxResult.Yes)
                return;
        }

        CancelPendingAutoSave(document);
        IsBusy = true;
        await document.SaveGate.WaitAsync();
        try
        {
            if (document.IsDeleted)
                return;
            var diskPlan = await _store.LoadPlanAsync(document.Id);
            if (diskPlan is null)
            {
                ReportStatus("该计划尚未保存，磁盘上没有可重新加载的版本。");
                ScheduleAutoSave(document);
                return;
            }
            document.ReplaceFromDisk(diskPlan);
            ReportStatus($"已从磁盘重新加载“{diskPlan.Name}”。");
        }
        catch (Exception ex)
        {
            var message = "重新加载失败，当前内容未变：" + ex.Message;
            ReportStatus(message);
            await ThemedMessageBox.ErrorAsync(message, I18nService.Instance.Translate("任务计划重新加载失败"));
            ScheduleAutoSave(document);
        }
        finally
        {
            document.SaveGate.Release();
            IsBusy = false;
        }
    }

    /// <summary>
    /// 整份计划操作只针对仍在会话中的文档，忙碌时不可操作。
    /// </summary>
    /// <param name="document">计划文档。</param>
    internal bool CanManagePlan(PuloniaTaskPlanDocumentViewModel? document)
        => !IsBusy && document is not null && AllDocuments.Contains(document) && !document.IsDeleted;

    /// <summary>
    /// 复制计划的当前草稿，以唯一名称加入同一列表并立即保存为独立计划。
    /// </summary>
    /// <param name="document">来源计划。</param>
    /// <returns>副本文档；复制失败返回 null。</returns>
    internal async Task<PuloniaTaskPlanDocumentViewModel?> CopyPlanAsync(PuloniaTaskPlanDocumentViewModel document)
    {
        if (!CanManagePlan(document))
            return null;
        IsBusy = true;
        try
        {
            var documents = document.Purpose == PuloniaTaskPlanPurpose.OneDragon ? OneDragonDocuments : Documents;
            var plan = PuloniaTaskJson.CopyPlan(document.Plan);
            var baseName = document.Name + " - 副本";
            var name = baseName;
            var suffix = 1;
            while (documents.Any(item => item.Name == name))
                name = baseName + " " + ++suffix;
            if (plan.RootTask.Name == plan.Name)
                plan.RootTask.Name = name;
            plan.Name = name;

            var copy = new PuloniaTaskPlanDocumentViewModel(plan, Clipboard, isNew: true);
            AddDocument(copy);
            // 副本紧邻来源计划，便于连续复制后比较编辑内容。
            documents.Move(documents.IndexOf(copy), documents.IndexOf(document) + 1);
            if (await SaveDocumentAsync(copy))
                ReportStatus($"已复制为“{name}”。副本的定时和快捷键触发默认关闭，可在触发方式中启用。");
            return copy;
        }
        catch (Exception ex)
        {
            var message = "复制计划失败：" + ex.Message;
            ReportStatus(message);
            await ThemedMessageBox.ErrorAsync(message, I18nService.Instance.Translate("无法复制任务计划"));
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 确认后等待当前保存结束，再删除计划文件并移出编辑会话；失败时保留草稿。
    /// </summary>
    /// <param name="document">要删除的计划。</param>
    /// <returns>删除成功返回 true。</returns>
    internal async Task<bool> DeletePlanAsync(PuloniaTaskPlanDocumentViewModel document)
    {
        if (!CanManagePlan(document))
            return false;
        var answer = await ThemedMessageBox.ShowAsync(
            string.Format(I18nService.Instance.Translate("确定删除任务计划“{0}”及其全部任务和触发配置？此操作无法撤销。\n"), document.Name)
            + I18nService.Instance.Translate("已有执行记录会保留；已开始的手动运行仍按提交时的内容继续执行。"),
            I18nService.Instance.Translate("删除任务计划"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes || !CanManagePlan(document))
            return false;

        IsBusy = true;
        CancelPendingAutoSave(document);
        await document.SaveGate.WaitAsync();
        try
        {
            // 除磁盘检查外也检查未保存草稿，避免删除后其他文档的自动保存失败。
            var reference = AllDocuments.FirstOrDefault(other => !ReferenceEquals(other, document)
                && EnumeratePlanReferenceIds(other.Plan.RootTask).Contains(document.Id));
            if (reference is not null)
                throw new InvalidOperationException($"计划“{reference.Name}”仍引用此计划，请先移除引用后再删除。");
            await _store.DeletePlanAsync(document.Id, document.Revision);

            // 只有文件删除成功才解除事件订阅；排队中的保存通过删除标记退出，不会重新写盘。
            var hadCollapsedNodes = document.GetCollapsedNodeIds().Count > 0;
            document.IsDeleted = true;
            DetachDocument(document);
            ReportStatus($"已删除任务计划“{document.Name}”，执行记录已保留。");
            await PersistPlanOrderAsync();
            // 被删计划有折叠记录时才重写展开状态，其余情况无需写盘。
            if (hadCollapsedNodes)
                ScheduleViewStateSave();
            return true;
        }
        catch (Exception ex)
        {
            var message = "删除计划失败，当前内容已保留：" + ex.Message;
            ReportStatus(message);
            await ThemedMessageBox.ErrorAsync(message, I18nService.Instance.Translate("无法删除任务计划"));
            return false;
        }
        finally
        {
            document.SaveGate.Release();
            // 删除失败时，等待期间被取消的自动保存需要重新安排。
            if (!document.IsDeleted)
                ScheduleAutoSave(document);
            IsBusy = false;
        }
    }

    /// <summary>
    /// 在普通计划列表中移动文档，并把当前顺序作为独立界面元数据持久化。
    /// </summary>
    /// <param name="document">被移动的计划。</param>
    /// <param name="insertIndex">拖拽目标插入位置。</param>
    /// <returns>顺序确有变化时返回 true。</returns>
    internal bool MoveDocument(PuloniaTaskPlanDocumentViewModel document, int insertIndex)
    {
        var sourceIndex = Documents.IndexOf(document);
        if (sourceIndex < 0)
            return false;
        var targetIndex = Math.Clamp(insertIndex, 0, Documents.Count);
        if (sourceIndex < targetIndex)
            targetIndex--;
        if (sourceIndex == targetIndex)
            return false;

        Documents.Move(sourceIndex, targetIndex);
        _ = PersistPlanOrderAsync();
        return true;
    }

    /// <summary>
    /// 保存计划列表顺序；失败只影响下次启动的显示顺序，不回滚当前编辑会话。
    /// </summary>
    private async Task PersistPlanOrderAsync()
    {
        try
        {
            await _store.SavePlanOrderAsync(AllDocuments.Select(document => document.Id).ToArray());
        }
        catch (Exception ex)
        {
            var message = "计划内容未受影响，但列表顺序保存失败：" + ex.Message;
            ReportStatus(message);
            await ThemedMessageBox.ErrorAsync(message, I18nService.Instance.Translate("无法保存计划顺序"));
        }
    }

    /// <summary>
    /// 判断新增引用是否会通过任意打开计划间的引用关系回到来源计划。
    /// </summary>
    /// <param name="source">发起引用的计划。</param>
    /// <param name="target">被引用的计划。</param>
    internal bool WouldCreatePlanReferenceCycle(PuloniaTaskPlanDocumentViewModel source,
        PuloniaTaskPlanDocumentViewModel target)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        return ReachesSource(target);

        bool ReachesSource(PuloniaTaskPlanDocumentViewModel current)
        {
            if (!visited.Add(current.Id))
                return false;
            foreach (var referencedId in EnumeratePlanReferenceIds(current.Plan.RootTask))
            {
                if (referencedId == source.Id)
                    return true;
                var referencedDocument = AllDocuments.FirstOrDefault(document => document.Id == referencedId);
                if (referencedDocument is not null && ReachesSource(referencedDocument))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 深度优先枚举任务树中的计划引用 ID。
    /// </summary>
    private static IEnumerable<string> EnumeratePlanReferenceIds(PuloniaTask task)
    {
        if (task.Source is { Kind: "plan", PlanId: { } planId })
            yield return planId;
        foreach (var child in task.Children)
        foreach (var referencedPlanId in EnumeratePlanReferenceIds(child))
            yield return referencedPlanId;
    }

    /// <summary>在明确节点位置写入创建窗口确认的完整任务；一条龙始终插入根清单。</summary>
    /// <param name="document">一条龙配置。</param>
    /// <param name="selected">当前选中的清单行，新任务插在其后；为空时追加到末尾。</param>
    /// <param name="task">待插入的任务。</param>
    internal void InsertOneDragonTask(PuloniaTaskPlanDocumentViewModel document, PuloniaTaskNodeViewModel? selected, PuloniaTask task)
    {
        if (!OneDragonDocuments.Contains(document) || document.IsDeleted) return;
        var root = document.RootNode;
        var index = selected is not null && ReferenceEquals(selected.Parent, root)
            ? root.Children.IndexOf(selected) + 1 : root.Children.Count;
        document.InsertNode(task, root, index);
        ReportStatus($"已添加“{task.Name}”。");
    }

    /// <summary>引用普通计划前保存草稿并检查循环；目标计划保持原菜单归属。</summary>
    /// <param name="document">一条龙配置。</param>
    /// <param name="selected">当前选中的清单行。</param>
    /// <param name="target">被引用的普通计划。</param>
    /// <exception cref="InvalidOperationException">目标不可引用或会形成循环。</exception>
    internal async Task AddOneDragonReferenceAsync(PuloniaTaskPlanDocumentViewModel document,
        PuloniaTaskNodeViewModel? selected, PuloniaTaskPlanDocumentViewModel target)
    {
        if (!Documents.Contains(target) || WouldCreatePlanReferenceCycle(document, target))
            throw new InvalidOperationException("此计划不可引用，或引用关系会形成循环。");
        if (!await SaveDocumentAsync(target)) return;
        InsertOneDragonTask(document, selected, new PuloniaTask
        {
            Name = target.Name, TaskType = "group",
            Source = new PuloniaTaskSource { Kind = "plan", PlanId = target.Id }
        });
    }

    /// <summary>导入确认后逐份原子保存并加入当前会话；部分失败保留已完成计划并由调用方反馈。</summary>
    /// <param name="result">导入预览确认后的计划。</param>
    internal async Task ImportPreparedAsync(PuloniaTaskImportResult result)
    {
        foreach (var plan in result.Plans)
        {
            var baseName = plan.Name; var suffix = 2;
            while (OneDragonDocuments.Any(d => d.Name == plan.Name)) plan.Name = baseName + $"（导入 {suffix++}）";
            // 归属来自导入入口，不以名称、任务类型或引用目标推断。
            plan.Purpose = PuloniaTaskPlanPurpose.OneDragon;
            var saved = await _store.SavePlanAsync(plan);
            // 保存后的同步可能已经先把它加入会话
            if (AllDocuments.All(document => document.Id != saved.Id))
                AddDocument(new PuloniaTaskPlanDocumentViewModel(saved, Clipboard, isNew: false));
        }
        await PersistPlanOrderAsync();
    }

    /// <summary>
    /// 当前计划是否可以提交运行。
    /// </summary>
    /// <param name="document">计划文档。</param>
    internal bool CanRunDocument(PuloniaTaskPlanDocumentViewModel? document) => !IsBusy && document is not null;

    /// <summary>
    /// 保存后运行计划，它的游戏没有打开时先打开。
    /// 开始时固定快照，随后编辑不会影响本次运行；页面执行入口默认不限时。
    /// </summary>
    /// <param name="document">要运行的计划。</param>
    /// <param name="startTaskAddress">从这个节点地址开始运行；为空时从头运行。</param>
    /// <param name="accounts">为哪些账号运行；为空时为界面选择的账号运行。</param>
    /// <param name="mode">多个账号的先后关系。</param>
    /// <returns>第一个账号的运行 ID；没有保存、用户取消或提交失败时为空，失败已经提示过。</returns>
    internal async Task<string?> RunPlanAsync(PuloniaTaskPlanDocumentViewModel document, string? startTaskAddress = null,
        IReadOnlyList<string>? accounts = null, PuloniaAccountRunMode mode = PuloniaAccountRunMode.Parallel)
    {
        if (!CanRunDocument(document))
            return null;
        // 1. 未保存的修改先写盘；执行时从磁盘读取计划，即使没有修改也经保存门等待进行中的自动保存完成
        if (!await SaveDocumentAsync(document))
            return null;

        // 2. 提交
        var request = new PuloniaTaskRequest { PlanId = document.Id, StartTaskAddress = startTaskAddress, Source = "ui" };
        ReportStatus($"正在提交“{document.Name}”……");
        var runId = Games is null
            ? await TaskService.EnqueueAsync(request)
            : await Games.StartRunAsync(accounts ?? [Games.CurrentAccountId], document.Name, request, mode);
        ReportStatus(runId is null ? "" : $"已提交“{document.Name}”，将按提交顺序执行；之后的修改不影响本次运行。");
        return runId;
    }

    /// <summary>
    /// 忙碌状态变化后刷新仓库同步命令。
    /// </summary>
    partial void OnIsBusyChanged(bool value) => SyncUsedRepositoriesCommand.NotifyCanExecuteChanged();

    /// <summary>
    /// 加载完成后刷新依赖加载状态的命令。
    /// </summary>
    partial void OnIsInitializedChanged(bool value) => SyncUsedRepositoriesCommand.NotifyCanExecuteChanged();
}
