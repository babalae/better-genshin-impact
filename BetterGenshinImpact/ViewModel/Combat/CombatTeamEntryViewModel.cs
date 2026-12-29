using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Combat;

/// <summary>
/// 任务的“战斗队伍”卡片草稿：选择默认、某支战斗队伍或单独设置，并始终显示实际生效的设置。
/// 只编辑节点参数中的一个值，提交由宿主负责。
/// </summary>
public sealed partial class CombatTeamEntryViewModel : ObservableObject
{
    /// <summary>任务支持的战斗设置范围。</summary>
    private readonly CombatSetupCapability _capability;

    /// <summary>载入时的参数值；缺失与 null 都表示使用默认。</summary>
    private readonly JToken? _original;

    /// <summary>战斗队伍目录与窗口入口；隔离环境为空。</summary>
    private readonly ICombatTeamService? _service;

    /// <summary>任务自己的附加检查，返回警示文字；没有问题时返回 null。</summary>
    private readonly Func<CombatSetup, string?>? _check;

    /// <summary>计划默认战斗队伍；为空时使用全局默认。</summary>
    private string? _planTeamId;

    /// <summary>实际生效的战斗设置；目录未加载、引用缺失或内容无效时为 null。</summary>
    public CombatSetup? EffectiveSetup { get; private set; }

    /// <summary>当前参数值：null 使用默认，含 team_id 为引用战斗队伍，其余为单独设置。</summary>
    public JToken? Value { get; private set; }

    /// <summary>是否相对载入时发生变化。</summary>
    public bool HasChanges => !IsSame(_original, Value);

    /// <summary>下拉按钮上的文字，例如“默认（主队）”“雷抗队”“单独设置”。</summary>
    [ObservableProperty] private string _selectedText = string.Empty;

    /// <summary>实际生效的设置摘要。</summary>
    [ObservableProperty] private string _summary = string.Empty;

    /// <summary>当前选择不能正常执行的原因；没有问题时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    /// <summary>是否需要显示警示。</summary>
    public bool HasWarning => Warning is not null;

    /// <summary>是否为单独设置，显示“编辑”按钮。</summary>
    [ObservableProperty] private bool _isCustom;

    /// <summary>下拉菜单内容。</summary>
    [ObservableProperty] private IReadOnlyList<CombatTeamOptionViewModel> _options = [];

    /// <summary>是否可以打开选择菜单和编辑弹窗。</summary>
    public bool CanSelect => _service?.Teams is not null;

    /// <summary>建立战斗队伍卡片；计划默认队伍由宿主随后通过 <see cref="SetPlanTeam"/> 提供。</summary>
    /// <param name="capability">任务支持的战斗设置范围。</param>
    /// <param name="value">节点参数中该位置的值；缺失或 null 表示使用默认。</param>
    /// <param name="service">战斗队伍目录与窗口入口；隔离环境可以为空。</param>
    /// <param name="check">任务自己的附加检查，返回警示文字。</param>
    public CombatTeamEntryViewModel(CombatSetupCapability capability, JToken? value, ICombatTeamService? service,
        Func<CombatSetup, string?>? check = null)
    {
        _capability = capability;
        _original = value?.DeepClone();
        _service = service;
        _check = check;
        Value = _original?.DeepClone();
        Refresh();
    }

    /// <summary>计划默认战斗队伍或目录变化后由宿主调用，只刷新显示，不改变参数值。</summary>
    /// <param name="planTeamId">计划默认战斗队伍；没有设置时为 null。</param>
    public void SetPlanTeam(string? planTeamId)
    {
        _planTeamId = planTeamId;
        Refresh();
    }

    /// <summary>按当前参数值、计划默认和目录重新计算显示内容。</summary>
    public void Refresh()
    {
        var teams = _service?.Teams;
        PuloniaCombatTeamResolution? resolution = null;
        string? problem = null;
        try
        {
            resolution = PuloniaCombatTeamResolver.Resolve(Value, _planTeamId, teams ?? new PuloniaCombatTeamSettings());
        }
        catch (JsonException ex)
        {
            problem = "战斗设置无效，请重新选择：" + ex.Message;
        }

        EffectiveSetup = resolution?.Setup;
        var source = resolution?.Source ?? PuloniaCombatTeamSource.Custom;
        IsCustom = source == PuloniaCombatTeamSource.Custom;
        var defaultName = DescribeDefault(teams);
        SelectedText = source switch
        {
            PuloniaCombatTeamSource.Custom => "单独设置",
            PuloniaCombatTeamSource.Task => resolution!.Team?.Name ?? "已指定",
            _ when resolution is { IsFallback: true, Team: { } fallback } => fallback.Name + "（默认）",
            _ => defaultName
        };
        // 目录未加载时不能判断引用是否缺失，只说明无法显示
        Summary = EffectiveSetup is not null ? CombatSetupText.Summary(EffectiveSetup)
            : teams is null && problem is null ? "战斗队伍尚未加载" : "没有可用的战斗设置";
        Warning = problem ?? (EffectiveSetup is { } setup ? DescribeWarning(setup, resolution!) : null);
        Options = teams is null ? [] : BuildOptions(teams, source, resolution, defaultName);
        OnPropertyChanged(nameof(CanSelect));
        EditCommand.NotifyCanExecuteChanged();
    }

    /// <summary>打开弹窗修改单独设置；初始内容为当前生效的设置，另存为战斗队伍后改为引用它。</summary>
    [RelayCommand(CanExecute = nameof(CanSelect))]
    private void Edit()
    {
        if (_service?.EditSetup(EffectiveSetup ?? new CombatSetup(), _capability) is not { } result)
            return;
        SetValue(result.SavedTeamId is { } teamId
            ? PuloniaCombatTeamResolver.CreateReference(teamId)
            : PuloniaCombatTeamResolver.ToParameter(result.Setup));
    }

    /// <summary>打开管理窗口，关闭后按最新目录刷新显示。</summary>
    [RelayCommand]
    private void Manage()
    {
        _service?.ManageTeams((Value as JObject)?.Value<string?>(PuloniaCombatTeamResolver.TeamIdField));
        Refresh();
    }

    /// <summary>修改参数值并通知宿主；与当前值相同时只刷新显示。</summary>
    /// <param name="value">新的参数值；null 表示使用默认。</param>
    private void SetValue(JToken? value)
    {
        // 改回载入时的选择时恢复原值，避免把格式差异当作修改
        var target = IsSame(_original, value) ? _original?.DeepClone() : value;
        var changed = !IsSame(Value, target);
        Value = target;
        Refresh();
        if (changed)
            OnPropertyChanged(nameof(Value));
    }

    /// <summary>默认选项的文字，括号内为实际使用的默认队伍。</summary>
    private string DescribeDefault(PuloniaCombatTeamSettings? teams)
        => teams is null ? "默认" : $"默认（{PuloniaCombatTeamResolver.Resolve(null, _planTeamId, teams).Team?.Name}）";

    /// <summary>检查引用、任务能力、策略文件和任务的附加要求，返回第一条问题。</summary>
    private string? DescribeWarning(CombatSetup setup, PuloniaCombatTeamResolution resolution)
    {
        if (resolution is { IsFallback: true, Team: { } fallback })
            return CombatTeamText.DescribeFallback(fallback);
        if (setup.Validate(_capability) is { } unsupported)
            return unsupported;
        return CombatStrategyResolver.Parse(setup.Strategy).Exists
            ? _check?.Invoke(setup)
            : "战斗策略不存在，请检查策略文件或重新选择。";
    }

    /// <summary>生成下拉菜单：默认、各战斗队伍、单独设置和管理；任务不支持的队伍置灰并说明原因。</summary>
    private IReadOnlyList<CombatTeamOptionViewModel> BuildOptions(PuloniaCombatTeamSettings teams,
        PuloniaCombatTeamSource source, PuloniaCombatTeamResolution? current, string defaultName)
    {
        var options = new List<CombatTeamOptionViewModel>
        {
            new()
            {
                Header = defaultName,
                IsSelected = source is PuloniaCombatTeamSource.Plan or PuloniaCombatTeamSource.Global && current is not { IsFallback: true },
                Command = new RelayCommand(() => SetValue(null))
            },
            CombatTeamOptionViewModel.Separator()
        };
        foreach (var team in teams.Teams)
        {
            var problem = team.Setup.Validate(_capability);
            options.Add(new CombatTeamOptionViewModel
            {
                Header = team.Name,
                Hint = problem ?? string.Empty,
                IsEnabled = problem is null,
                IsSelected = source == PuloniaCombatTeamSource.Task && ReferenceEquals(team, current?.Team),
                Command = new RelayCommand(() => SetValue(PuloniaCombatTeamResolver.CreateReference(team.Id)))
            });
        }
        options.Add(CombatTeamOptionViewModel.Separator());
        options.Add(new CombatTeamOptionViewModel { Header = I18nService.Instance.Translate("单独设置…"), IsSelected = IsCustom, Command = EditCommand });
        options.Add(new CombatTeamOptionViewModel { Header = I18nService.Instance.Translate("管理战斗队伍…"), Command = ManageCommand });
        return options;
    }

    /// <summary>比较两个参数值；缺失与 null 相同。</summary>
    private static bool IsSame(JToken? left, JToken? right)
    {
        var leftEmpty = left is null || left.Type == JTokenType.Null;
        var rightEmpty = right is null || right.Type == JTokenType.Null;
        return leftEmpty || rightEmpty ? leftEmpty == rightEmpty : JToken.DeepEquals(left, right);
    }
}
