using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>点击条目的按钮要做的事。</summary>
public enum QuickRunItemAction
{
    /// <summary>不能执行，按钮上写明原因。</summary>
    None,

    /// <summary>运行。</summary>
    Run,

    /// <summary>没刷新或不开放，先在卡片下方提示，按钮变为“确认运行”。</summary>
    AskConfirm,

    /// <summary>已经提示过，再点一次就运行。</summary>
    ConfirmRun,

    /// <summary>停止正在执行的运行，或取消排队。</summary>
    Stop,

    /// <summary>打开脚本仓库进行同步。</summary>
    SyncRepository,

    /// <summary>打开对应页面。</summary>
    Open
}

/// <summary>一个可以运行的条目：说明从哪里来、现在能不能跑，以及唯一的动作。脚本等名称较长的条目显示为一行，其余显示为卡片。</summary>
public sealed partial class QuickRunItemCardViewModel : QuickRunCardViewModel
{
    /// <summary>条目；曾经运行过但仓库中已经没有时为 null。</summary>
    public QuickRunItem? Item { get; }

    /// <summary>条目唯一键。</summary>
    public string Key { get; }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override string Caption => Item is null ? string.Empty : QuickRunText.GetCaption(Item);

    /// <inheritdoc />
    public override string TileKind => Item is null ? "other" : QuickRunText.GetTileKind(Item.Kind);

    /// <inheritdoc />
    public override string? TileIcon => Item?.Icon;

    /// <inheritdoc />
    public override int Rarity => Item?.Rarity ?? 0;

    /// <summary>是否显示为一行：脚本、独立任务，以及仓库里已经没有的内容。</summary>
    public bool IsRow => Item is null or { Kind: QuickRunItemKind.Script or QuickRunItemKind.SoloTask };

    /// <summary>是否说明上次运行时间，用于“常用”。</summary>
    public bool IsRecent { get; init; }

    /// <summary>来源、队伍和上次运行时间，显示为一行时使用。</summary>
    [ObservableProperty] private string _description = string.Empty;

    /// <summary>当前状态，例如“今天开放”“可跑 4/6 条，约 30 个”。</summary>
    [ObservableProperty] private string _statusText = string.Empty;

    /// <summary>按钮动作。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText), nameof(HasAction), nameof(IsPrimaryAction), nameof(HasPlayIcon))]
    private QuickRunItemAction _action;

    /// <summary>正在进行的运行；没有时为 null。</summary>
    public string? RunId { get; private set; }

    /// <summary>是否在排队，按钮显示为“取消”。</summary>
    private bool _isQueued;

    /// <summary>条目现在的状态；没有刷新过时为 null。</summary>
    private QuickRunStatus? _status;

    /// <inheritdoc />
    public override string ActionText => Action switch
    {
        QuickRunItemAction.Run or QuickRunItemAction.AskConfirm => I18nService.Instance.Translate("运行"),
        QuickRunItemAction.ConfirmRun => I18nService.Instance.Translate("确认运行"),
        QuickRunItemAction.Stop => _isQueued ? I18nService.Instance.Translate("取消") : I18nService.Instance.Translate("停止"),
        QuickRunItemAction.SyncRepository => I18nService.Instance.Translate("需同步脚本"),
        QuickRunItemAction.Open => I18nService.Instance.Translate("打开"),
        _ => RunId is not null ? I18nService.Instance.Translate("正在停止")
            : Item?.Kind == QuickRunItemKind.WeeklyBoss ? I18nService.Instance.Translate("需手动挑战")
            : Item?.Kind == QuickRunItemKind.Boss ? I18nService.Instance.Translate("暂不支持")
            : Item?.IsRoute == true ? I18nService.Instance.Translate("没有路线") : string.Empty
    };

    /// <inheritdoc />
    public override bool HasAction => Action != QuickRunItemAction.None;

    /// <inheritdoc />
    public override bool IsPrimaryAction => HasPlayIcon || Action == QuickRunItemAction.ConfirmRun;

    /// <inheritdoc />
    public override bool HasPlayIcon => Action is QuickRunItemAction.Run or QuickRunItemAction.AskConfirm;

    /// <summary>建立条目。</summary>
    /// <param name="item">条目。</param>
    public QuickRunItemCardViewModel(QuickRunItem item)
    {
        Item = item;
        Key = item.Key;
        Name = item.Title;
    }

    /// <summary>建立已经找不到内容的最近运行。</summary>
    /// <param name="key">条目唯一键。</param>
    /// <param name="name">上次显示的名称。</param>
    public QuickRunItemCardViewModel(string key, string name)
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

        // 1. 来源、队伍、上次运行；卡片上放不下，鼠标停留时完整列出
        _status = service.GetStatus(Item);
        var description = new List<string> { QuickRunText.DescribeSource(Item) };
        if (Item.Kind == QuickRunItemKind.LeyLine) description.Add(service.GetLeyLineCountry(Item));
        if (service.DescribeTeam(Item) is { } team) description.Add(string.Format(I18nService.Instance.Translate("队伍 {0}"), team));
        if (IsRecent && entry?.LastRunAt is { } lastRunAt) description.Add(QuickRunText.DescribeLastRun(lastRunAt, DateTimeOffset.Now));
        Description = string.Join(" · ", description);
        // 首领的卡片标题是材料，其他条目的完整名称已经包含标题
        var fullName = Item.Name.Contains(Name, StringComparison.Ordinal) ? Item.Name : Name + " · " + Item.Name;
        ToolTip = string.Join("\n", new[] { fullName, _status.Text }.Concat(description)
            .Append(QuickRunText.DescribeUsers(service.Index.GetUsers(Item))).Where(text => text.Length > 0));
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
            BadgeText = run.State == QuickRunRunState.Running ? I18nService.Instance.Translate("运行中") : StatusText;
            StatusKind = "running";
            Notice = string.Empty;
            Action = run.State == QuickRunRunState.Stopping ? QuickRunItemAction.None : QuickRunItemAction.Stop;
            OnPropertyChanged(nameof(ActionText));
            return;
        }

        // 3. 条目状态；刷新时保留已经显示的提示
        StatusText = _status.Text;
        BadgeText = _status.Badge;
        StatusKind = _status.Availability is QuickRunAvailability.Ready ? "ready" : "";
        Action = _status.Availability switch
        {
            QuickRunAvailability.Ready => QuickRunItemAction.Run,
            QuickRunAvailability.NeedsConfirm => Action == QuickRunItemAction.ConfirmRun ? QuickRunItemAction.ConfirmRun : QuickRunItemAction.AskConfirm,
            QuickRunAvailability.NeedsRepository => QuickRunItemAction.SyncRepository,
            QuickRunAvailability.Open => QuickRunItemAction.Open,
            _ => QuickRunItemAction.None
        };
        if (Action != QuickRunItemAction.ConfirmRun) Notice = string.Empty;
        OnPropertyChanged(nameof(ActionText));
    }

    /// <summary>等待确认或取消等待；不需要确认的条目忽略。</summary>
    /// <param name="isConfirming">是否等待确认。</param>
    public void SetConfirming(bool isConfirming)
    {
        if (Item is null || Action is not (QuickRunItemAction.AskConfirm or QuickRunItemAction.ConfirmRun)) return;
        Action = isConfirming ? QuickRunItemAction.ConfirmRun : QuickRunItemAction.AskConfirm;
        Notice = !isConfirming ? string.Empty
            : Item.IsRoute ? I18nService.Instance.Translate("还没刷新，确认后全部重跑")
            : string.Format(I18nService.Instance.Translate("{0}才开放"), _status?.Badge);
        // 完整的原因放在鼠标停留的说明里
        if (isConfirming && _status?.ConfirmText is { } reason) ToolTip = reason;
    }
}
