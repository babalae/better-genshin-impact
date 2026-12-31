using BetterGenshinImpact.Service.I18n;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>队伍总览：每个用途使用哪支队伍。队伍本身的策略和打法在战斗队伍窗口中设置。</summary>
public sealed class QuickRunTeamOverviewViewModel : QuickRunPanelViewModel
{
    /// <summary>各特定角色要求用在哪里。</summary>
    private static readonly IReadOnlyDictionary<QuickRunNeeds, string> CharacterDescriptions = new Dictionary<QuickRunNeeds, string>
    {
        [QuickRunNeeds.Nahida] = I18nService.Instance.Translate("用元素战技隔空采集的路线"),
        [QuickRunNeeds.Mining] = I18nService.Instance.Translate("挖矿的路线，例如夜泊石、石珀、水晶块"),
        [QuickRunNeeds.Linnea] = I18nService.Instance.Translate("使用莉奈娅专用挖矿动作的路线"),
        [QuickRunNeeds.Hydro] = I18nService.Instance.Translate("采集前要先附着水元素的路线"),
        [QuickRunNeeds.Electro] = I18nService.Instance.Translate("采集前要先附着雷元素的路线"),
        [QuickRunNeeds.Anemo] = I18nService.Instance.Translate("采集前要先附着风元素的路线"),
        [QuickRunNeeds.Pyro] = I18nService.Instance.Translate("采集前要先附着火元素的路线")
    };

    /// <summary>快速运行服务。</summary>
    private readonly QuickRunService _service;

    /// <summary>保存队伍选择。</summary>
    private readonly QuickRunTeamSaver _teamSaver;

    /// <summary>常用的三种用途。</summary>
    public IReadOnlyList<QuickRunTeamRowViewModel> Purposes { get; }

    /// <summary>需要特定角色的路线。</summary>
    public IReadOnlyList<QuickRunTeamRowViewModel> Characters { get; }

    /// <summary>建立队伍总览。</summary>
    /// <param name="service">快速运行服务。</param>
    /// <param name="teamSaver">保存队伍选择。</param>
    public QuickRunTeamOverviewViewModel(QuickRunService service, QuickRunTeamSaver teamSaver)
        : base(I18nService.Instance.Translate("队伍"), I18nService.Instance.Translate("改这里，所有用到它的素材一起变"), "other")
    {
        _service = service;
        _teamSaver = teamSaver;
        Purposes =
        [
            new QuickRunTeamRowViewModel(this, I18nService.Instance.Translate("打秘境和首领"), I18nService.Instance.Translate("全局默认战斗队伍，任务计划里没有单独选队伍的战斗任务也使用它"), QuickRunTeamPurpose.Combat),
            new QuickRunTeamRowViewModel(this, I18nService.Instance.Translate("打怪路线"), I18nService.Instance.Translate("怪物掉落，以及途中要打怪的采集"), QuickRunTeamPurpose.RouteCombat),
            new QuickRunTeamRowViewModel(this, I18nService.Instance.Translate("采集"), I18nService.Instance.Translate("特产、矿物、食材"), QuickRunTeamPurpose.Collect)
        ];
        Characters = QuickRunNeedsExtensions.AllCharacters.Select(need =>
            new QuickRunTeamRowViewModel(this, need.DescribeCharacters(), CharacterDescriptions[need], QuickRunTeamPurpose.Characters, need)).ToArray();
    }

    /// <summary>为一行建立队伍选择。</summary>
    /// <param name="row">用途。</param>
    /// <returns>队伍选择。</returns>
    internal QuickRunTeamPickerViewModel CreatePicker(QuickRunTeamRowViewModel row)
    {
        var settings = _service.Settings.Teams;
        var resolver = _service.TeamResolver;
        var defaultTeam = _service.Teams.DefaultTeam;
        return row.Purpose switch
        {
            // 默认战斗队伍没有填队伍名时等于使用当前队伍；还没有确认过时提示选择
            QuickRunTeamPurpose.Combat => new QuickRunTeamPickerViewModel(_service.Teams, !resolver.IsCombatReady ? null
                    : defaultTeam.Setup.PartyName.Length == 0 ? new QuickRunTeamChoice(QuickRunTeamMode.Current)
                    : new QuickRunTeamChoice(QuickRunTeamMode.Team, defaultTeam.Id),
                resolver.IsCombatReady ? null : I18nService.Instance.Translate("还没选，运行时再问"), allowsCondition: false),
            QuickRunTeamPurpose.RouteCombat => new QuickRunTeamPickerViewModel(_service.Teams, settings.RouteCombat, I18nService.Instance.Translate("跟随“打秘境和首领”"),
                _service.HasPartyConditions),
            QuickRunTeamPurpose.Collect => new QuickRunTeamPickerViewModel(_service.Teams, resolver.Collect,
                resolver.Collect is null ? I18nService.Instance.Translate("还没选，运行时再问") : null, _service.HasPartyConditions),
            _ => new QuickRunTeamPickerViewModel(_service.Teams, resolver.GetCharacter(row.Character), I18nService.Instance.Translate("没设置，遇到时再问"), _service.HasPartyConditions)
        };
    }

    /// <summary>保存一行的选择，并刷新各行的队伍列表。</summary>
    /// <param name="row">用途。</param>
    internal async Task SaveAsync(QuickRunTeamRowViewModel row)
    {
        var picker = row.Team;
        if (picker.Error is { } error)
        {
            Message = error;
            return;
        }

        await SaveAsync(() => _teamSaver.SaveAsync(picker, row.Purpose, row.Character));
        if (Message.Length > 0) return;
        // 已经保存的填写不再保留，其余行只刷新队伍列表
        picker.PartyName = string.Empty;
        Reload();
    }

    /// <summary>按最新设置和战斗队伍目录刷新各行。</summary>
    public void Reload()
    {
        foreach (var row in Purposes.Concat(Characters)) row.Reload();
    }
}
