using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 计划的“默认战斗队伍”选择，新一条龙页与任务计划页共用：没有单独选择队伍的战斗任务都使用它。
/// 修改走文档的自动保存与撤销。
/// </summary>
public sealed partial class PuloniaDefaultCombatTeamViewModel : ObservableObject
{
    /// <summary>战斗队伍管理窗口入口；测试直接构造时为空。</summary>
    private readonly ICombatTeamService? _service;

    /// <summary>当前计划文档。</summary>
    private PuloniaTaskPlanDocumentViewModel? _document;

    /// <summary>下拉按钮上的文字：队伍名，或“全局默认（主队）”。</summary>
    [ObservableProperty] private string _selectedText = string.Empty;

    /// <summary>选择的队伍已不存在等提示；没有问题时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    /// <summary>是否需要显示提示。</summary>
    public bool HasWarning => Warning is not null;

    /// <summary>是否显示：计划中有战斗任务或计划引用，或已经选择了默认队伍。</summary>
    [ObservableProperty] private bool _isVisible;

    /// <summary>下拉菜单内容。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    private IReadOnlyList<CombatTeamOptionViewModel> _options = [];

    /// <summary>是否可以打开选择菜单。</summary>
    public bool CanSelect => Options.Count > 0;

    /// <summary>建立默认战斗队伍选择。</summary>
    /// <param name="service">战斗队伍管理窗口入口；为空时不能打开管理窗口。</param>
    public PuloniaDefaultCombatTeamViewModel(ICombatTeamService? service) => _service = service;

    /// <summary>切换到另一份计划，并随它的内容和战斗队伍目录刷新。</summary>
    /// <param name="document">当前计划；没有选择时为 null。</param>
    public void SetDocument(PuloniaTaskPlanDocumentViewModel? document)
    {
        if (_document is { } old)
        {
            old.ContentChanged -= OnDocumentChanged;
            old.CombatTeamsChanged -= OnDocumentChanged;
            old.PropertyChanged -= OnDocumentPropertyChanged;
        }
        _document = document;
        if (document is not null)
        {
            document.ContentChanged += OnDocumentChanged;
            document.CombatTeamsChanged += OnDocumentChanged;
            document.PropertyChanged += OnDocumentPropertyChanged;
        }
        Refresh();
    }

    /// <summary>计划内容或战斗队伍目录变化后刷新。</summary>
    private void OnDocumentChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>从磁盘重新载入会重建任务树，此时计划默认队伍也可能变化。</summary>
    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PuloniaTaskPlanDocumentViewModel.RootNode))
            Refresh();
    }

    /// <summary>按计划与目录重新生成显示内容。</summary>
    private void Refresh()
    {
        var teams = _document?.CombatTeams;
        IsVisible = teams is not null && _document!.UsesCombatTeams;
        if (teams is null)
        {
            SelectedText = string.Empty;
            Warning = null;
            Options = [];
            return;
        }

        var selectedId = _document!.CombatTeamId;
        var globalText = $"账号默认（{teams.DefaultTeam.Name}）";
        var selected = teams.Find(selectedId);
        SelectedText = selected?.Name ?? globalText;
        Warning = selectedId is not null && selected is null ? CombatTeamText.DescribeFallback(teams.DefaultTeam) : null;
        Options = BuildOptions(teams, selectedId, globalText);
    }

    /// <summary>生成下拉菜单：账号默认、各战斗队伍和管理入口。</summary>
    private IReadOnlyList<CombatTeamOptionViewModel> BuildOptions(PuloniaCombatTeamSettings teams, string? selectedId, string globalText)
    {
        var options = new List<CombatTeamOptionViewModel>
        {
            new() { Header = globalText, IsSelected = selectedId is null, Command = new RelayCommand(() => Select(null)) },
            CombatTeamOptionViewModel.Separator()
        };
        foreach (var team in teams.Teams)
            options.Add(new CombatTeamOptionViewModel
            {
                Header = team.Name, IsSelected = team.Id == selectedId, Command = new RelayCommand(() => Select(team.Id))
            });
        options.Add(CombatTeamOptionViewModel.Separator());
        options.Add(new CombatTeamOptionViewModel { Header = I18nService.Instance.Translate("管理战斗队伍…"), Command = ManageCommand });
        return options;
    }

    /// <summary>修改计划默认战斗队伍；文档变化事件负责刷新显示。</summary>
    private void Select(string? teamId)
    {
        if (_document is { } document)
            document.CombatTeamId = teamId;
    }

    /// <summary>打开战斗队伍管理窗口，并选中当前计划的默认队伍。</summary>
    [RelayCommand]
    private void Manage() => _service?.ManageTeams(_document?.CombatTeamId);
}
