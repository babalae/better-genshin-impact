using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>点击一行右侧按钮要做的事。</summary>
public enum QuickRunRowAction
{
    /// <summary>没有按钮。</summary>
    None,

    /// <summary>运行。</summary>
    Run,

    /// <summary>没刷新或不开放，先在行内确认。</summary>
    Confirm,

    /// <summary>收起行内确认。</summary>
    CancelConfirm,

    /// <summary>停止正在执行的运行，或取消排队。</summary>
    Stop,

    /// <summary>打开脚本仓库进行同步。</summary>
    SyncRepository,

    /// <summary>打开对应页面。</summary>
    Open
}

/// <summary>一个可以运行的条目：左侧说明来源和队伍，右侧是当前状态和唯一的动作。</summary>
public sealed partial class QuickRunItemRowViewModel : QuickRunRowViewModel
{
    /// <summary>搜索结果中最多列出的角色数。</summary>
    private const int MaxUserCount = 6;

    /// <summary>条目；曾经运行过但仓库中已经没有时为 null。</summary>
    public QuickRunItem? Item { get; }

    /// <summary>条目唯一键。</summary>
    public string Key { get; }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override string TileKind => Item is null ? "other" : QuickRunText.GetTileKind(Item.Kind);

    /// <inheritdoc />
    public override string? TileIcon => Item?.Icon;

    /// <summary>需要它的角色，只在搜索结果中列出；点击后打开角色页。</summary>
    public IReadOnlyList<string> Users { get; private init; } = [];

    /// <summary>没有列出的其余角色说明。</summary>
    public string MoreUsersText { get; private init; } = string.Empty;

    /// <summary>是否列出角色。</summary>
    public bool HasUsers => Users.Count > 0;

    /// <summary>是否显示上次运行时间和固定按钮，用于首页。</summary>
    public bool IsRecent { get; init; }

    /// <summary>来源、队伍和上次运行时间。</summary>
    [ObservableProperty] private string _description = string.Empty;

    /// <summary>当前状态，例如“今天开放”“可跑 4/6 条，约 30 个”。</summary>
    [ObservableProperty] private string _statusText = string.Empty;

    /// <summary>状态颜色键：ready 可以运行，running 进行中，其余为中性。</summary>
    [ObservableProperty] private string _statusKind = string.Empty;

    /// <summary>按钮动作。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText), nameof(HasAction), nameof(IsPrimaryAction))]
    private QuickRunRowAction _action;

    /// <summary>是否正在等待行内确认。</summary>
    [ObservableProperty] private bool _isConfirming;

    /// <summary>行内确认的说明。</summary>
    [ObservableProperty] private string _confirmText = string.Empty;

    /// <summary>是否固定在首页。</summary>
    [ObservableProperty] private bool _isPinned;

    /// <summary>是否可以打开设置。</summary>
    [ObservableProperty] private bool _canEditSettings;

    /// <summary>正在进行的运行；没有时为 null。</summary>
    public string? RunId { get; private set; }

    /// <summary>是否在排队，按钮显示为“取消”。</summary>
    private bool _isQueued;

    /// <summary>按钮文字。</summary>
    public string ActionText => Action switch
    {
        QuickRunRowAction.Run => I18nService.Instance.Translate("运行"),
        QuickRunRowAction.Confirm => I18nService.Instance.Translate("仍要运行"),
        QuickRunRowAction.CancelConfirm => I18nService.Instance.Translate("取消"),
        QuickRunRowAction.Stop => _isQueued ? I18nService.Instance.Translate("取消") : I18nService.Instance.Translate("停止"),
        QuickRunRowAction.SyncRepository => I18nService.Instance.Translate("同步"),
        QuickRunRowAction.Open => I18nService.Instance.Translate("打开"),
        _ => string.Empty
    };

    /// <summary>是否有按钮。</summary>
    public bool HasAction => Action != QuickRunRowAction.None;

    /// <summary>是否用强调色显示按钮。</summary>
    public bool IsPrimaryAction => Action == QuickRunRowAction.Run;

    /// <summary>行内确认按钮的文字。</summary>
    public string ConfirmActionText => Item?.IsRoute == true ? I18nService.Instance.Translate("忽略刷新，全部再跑") : I18nService.Instance.Translate("确定运行");

    /// <summary>建立条目行。</summary>
    /// <param name="item">条目。</param>
    /// <param name="users">需要它的角色；不显示时为空。</param>
    public QuickRunItemRowViewModel(QuickRunItem item, IReadOnlyList<string>? users = null)
    {
        Item = item;
        Key = item.Key;
        Name = item.Name;
        if (users is not { Count: > 0 }) return;
        Users = users.Take(MaxUserCount).ToArray();
        if (users.Count > MaxUserCount) MoreUsersText = string.Format(I18nService.Instance.Translate("等 {0} 名角色"), users.Count);
    }

    /// <summary>建立已经找不到内容的最近运行。</summary>
    /// <param name="key">条目唯一键。</param>
    /// <param name="name">上次显示的名称。</param>
    public QuickRunItemRowViewModel(string key, string name)
    {
        Key = key;
        Name = name;
    }

    /// <summary>按当前设置、路线完成记录和运行情况刷新显示。</summary>
    /// <param name="service">快速运行服务。</param>
    /// <param name="run">这一条没有结束的运行；没有时为 null。</param>
    public void Refresh(QuickRunService service, QuickRunRunSummary? run)
    {
        var entry = service.Settings.Entries.GetValueOrDefault(Key);
        IsPinned = entry?.IsPinned == true;
        RunId = run?.RunId;
        if (Item is null)
        {
            Description = I18nService.Instance.Translate("脚本仓库里已经没有这一项");
            return;
        }

        // 1. 来源、队伍、上次运行
        var description = new List<string> { QuickRunText.DescribeSource(Item) };
        if (service.DescribeTeam(Item) is { } team) description.Add(team);
        if (IsRecent && entry?.LastRunAt is { } lastRunAt) description.Add(QuickRunText.DescribeLastRun(lastRunAt, DateTimeOffset.Now));
        Description = string.Join(" · ", description);
        CanEditSettings = Item.IsSupported && Item.Kind is not (QuickRunItemKind.WeeklyBoss or QuickRunItemKind.SoloTask)
                                           && (!Item.IsRoute || Item.Routes.Count > 0);

        // 2. 正在进行的运行优先于条目状态
        if (run is not null)
        {
            _isQueued = run.State == QuickRunRunState.Queued;
            StatusText = run.State switch
            {
                QuickRunRunState.Queued => I18nService.Instance.Translate("排队中"),
                QuickRunRunState.Stopping => I18nService.Instance.Translate("正在停止"),
                _ => run.Total > 1 ? string.Format(I18nService.Instance.Translate("运行中 {0}/{1} 条"), Math.Min(run.Finished + 1, run.Total), run.Total) : I18nService.Instance.Translate("运行中")
            };
            StatusKind = "running";
            IsConfirming = false;
            Action = run.State == QuickRunRunState.Stopping ? QuickRunRowAction.None : QuickRunRowAction.Stop;
            OnPropertyChanged(nameof(ActionText));
            return;
        }

        // 3. 条目状态；刷新时保留已经展开的确认
        var status = service.GetStatus(Item);
        StatusText = status.Text;
        StatusKind = status.Availability is QuickRunAvailability.Ready ? "ready" : "";
        ConfirmText = status.ConfirmText ?? string.Empty;
        if (status.Availability != QuickRunAvailability.NeedsConfirm) IsConfirming = false;
        Action = status.Availability switch
        {
            QuickRunAvailability.Ready => QuickRunRowAction.Run,
            QuickRunAvailability.NeedsConfirm => IsConfirming ? QuickRunRowAction.CancelConfirm : QuickRunRowAction.Confirm,
            QuickRunAvailability.NeedsRepository => QuickRunRowAction.SyncRepository,
            QuickRunAvailability.Open => QuickRunRowAction.Open,
            _ => QuickRunRowAction.None
        };
    }

    /// <summary>展开或收起行内确认。</summary>
    /// <param name="isConfirming">是否展开。</param>
    public void SetConfirming(bool isConfirming)
    {
        IsConfirming = isConfirming;
        Action = isConfirming ? QuickRunRowAction.CancelConfirm : QuickRunRowAction.Confirm;
    }
}
