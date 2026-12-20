using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>可选的路线方案。</summary>
/// <param name="Key">方案标识。</param>
/// <param name="Name">方案名称。</param>
/// <param name="Description">条数、数量和需要的角色。</param>
public sealed record QuickRunRouteChoice(string Key, string Name, string Description)
{
    /// <summary>读屏使用名称。</summary>
    /// <returns>名称。</returns>
    public override string ToString() => Name;
}

/// <summary>可选的设置方案；<paramref name="Id"/> 为 null 表示不使用。</summary>
/// <param name="Id">方案 ID。</param>
/// <param name="Name">方案名称。</param>
public sealed record QuickRunProfileChoice(string? Id, string Name)
{
    /// <summary>下拉框使用名称。</summary>
    /// <returns>名称。</returns>
    public override string ToString() => Name;
}

/// <summary>采集和怪物路线的单项设置：路线方案、没刷新的是否也跑、队伍和设置方案；修改后立即保存。</summary>
public sealed partial class QuickRunRouteSettingsViewModel : QuickRunPanelViewModel
{
    /// <summary>快速运行服务。</summary>
    private readonly QuickRunService _service;

    /// <summary>保存队伍选择。</summary>
    private readonly QuickRunTeamSaver _teamSaver;

    /// <summary>条目。</summary>
    private readonly QuickRunItem _item;

    /// <summary>正在载入设置，期间的属性变化不保存。</summary>
    private bool _isLoading;

    /// <summary>路线方案。</summary>
    public IReadOnlyList<QuickRunRouteChoice> Routes { get; }

    /// <summary>设置方案。</summary>
    public IReadOnlyList<QuickRunProfileChoice> Profiles { get; }

    /// <summary>选中的路线方案。</summary>
    [ObservableProperty] private QuickRunRouteChoice? _selectedRoute;

    /// <summary>没刷新的路线是否也跑。</summary>
    [ObservableProperty] private bool _ignoresCooldown;

    /// <summary>选中的设置方案。</summary>
    [ObservableProperty] private QuickRunProfileChoice? _selectedProfile;

    /// <summary>队伍选择。</summary>
    [ObservableProperty] private QuickRunTeamPickerViewModel _team = null!;

    /// <summary>建立路线条目的设置。</summary>
    /// <param name="item">条目。</param>
    /// <param name="service">快速运行服务。</param>
    /// <param name="teamSaver">保存队伍选择。</param>
    /// <param name="run">运行按钮的处理方法。</param>
    public QuickRunRouteSettingsViewModel(QuickRunItem item, QuickRunService service, QuickRunTeamSaver teamSaver, Func<Task> run)
        : base(item, run)
    {
        _item = item;
        _service = service;
        _teamSaver = teamSaver;
        Routes = item.Routes.Select(option => new QuickRunRouteChoice(option.Key, option.Name, Describe(option))).ToArray();
        Profiles = [new QuickRunProfileChoice(null, "不使用"), .. service.Profiles.Select(profile => new QuickRunProfileChoice(profile.Id, profile.Name))];
        Load();
    }

    /// <summary>恢复默认设置，保留固定和运行记录。</summary>
    [RelayCommand]
    private async Task ResetAsync()
    {
        await SaveAsync(async () =>
        {
            await _service.UpdateAsync(settings => settings.GetOrAddEntry(_item.Key).ResetOptions());
            await _service.RefreshStateAsync();
        });
        Load();
    }

    /// <summary>使用刚填写的游戏内队伍名。</summary>
    [RelayCommand]
    private async Task SavePartyAsync()
    {
        if (Team.Error is { } error)
        {
            Message = error;
            return;
        }

        await SaveTeamAsync();
        LoadTeam();
    }

    /// <summary>从当前设置载入。</summary>
    private void Load()
    {
        _isLoading = true;
        var entry = _service.GetEntry(_item);
        var selected = _service.GetRouteOption(_item)?.Key;
        SelectedRoute = Routes.FirstOrDefault(route => route.Key == selected);
        IgnoresCooldown = entry.IgnoresCooldown;
        SelectedProfile = Profiles.FirstOrDefault(profile => profile.Id == entry.ProfileId) ?? Profiles[0];
        LoadTeam();
        _isLoading = false;
    }

    /// <summary>重新列出队伍，选中当前选择。</summary>
    private void LoadTeam()
    {
        var entry = _service.GetEntry(_item);
        var needs = _service.GetRouteOption(_item)?.Needs ?? QuickRunNeeds.None;
        var shared = _service.TeamResolver.ResolveRoute(null, needs);
        var inherit = shared.Choice is { } choice ? $"默认（{_service.TeamResolver.Describe(choice)}）"
            : shared.Gap == QuickRunTeamGap.Characters ? $"默认（需要{shared.MissingCharacters.DescribeCharacters()}，还没选）" : "默认（还没选）";
        Team = new QuickRunTeamPickerViewModel(_service.Teams, entry.Team, inherit, _service.HasPartyConditions);
        Team.PropertyChanged += (_, e) =>
        {
            // 选择已有队伍立即保存；填写队伍名要等用户点“使用这支队伍”
            if (e.PropertyName == nameof(QuickRunTeamPickerViewModel.Selected) && Team is { Selected: not null, IsEnteringName: false })
                _ = SaveTeamAsync();
        };
    }

    /// <summary>保存队伍，只用于这一条。</summary>
    private Task SaveTeamAsync()
    {
        var picker = Team;
        return SaveAsync(() => _teamSaver.SaveAsync(picker, QuickRunTeamPurpose.Entry, entryKey: _item.Key));
    }

    /// <summary>换路线方案后，默认队伍可能随要求变化。</summary>
    partial void OnSelectedRouteChanged(QuickRunRouteChoice? value)
    {
        if (_isLoading || value is null) return;
        _ = SaveRouteAsync(value.Key);
    }

    /// <summary>保存“没刷新的也跑”。</summary>
    partial void OnIgnoresCooldownChanged(bool value) => SaveOption(entry => entry.IgnoresCooldown = value);

    /// <summary>保存设置方案。</summary>
    partial void OnSelectedProfileChanged(QuickRunProfileChoice? value)
    {
        if (value is not null) SaveOption(entry => entry.ProfileId = value.Id);
    }

    /// <summary>保存路线方案并刷新默认队伍。</summary>
    private async Task SaveRouteAsync(string key)
    {
        await SaveAsync(() => _service.UpdateAsync(settings => settings.GetOrAddEntry(_item.Key).RouteOption = key));
        if (!Team.IsEnteringName) LoadTeam();
    }

    /// <summary>保存一项设置；载入期间的变化忽略。</summary>
    private void SaveOption(Action<QuickRunEntry> update)
    {
        if (!_isLoading) _ = SaveAsync(() => _service.UpdateAsync(settings => update(settings.GetOrAddEntry(_item.Key))));
    }

    /// <summary>说明一套方案，例如“6 条，约 41 个 · 需要纳西妲”。</summary>
    private static string Describe(QuickRunRouteOption option)
    {
        var text = $"{option.Routes.Count} 条" + (option.Count is { } count ? $"，约 {count} 个" : "");
        if (option.Needs.GetCharacters().Count > 0) text += " · 需要" + option.Needs.DescribeCharacters();
        return option.Needs.HasFlag(QuickRunNeeds.Fight) ? text + " · 途中战斗" : text;
    }
}
