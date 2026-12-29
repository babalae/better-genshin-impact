using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 战斗队伍管理：左侧列表，右侧编辑选中的队伍。整个目录是一份草稿，切换队伍不丢失修改，
/// 点击“保存”后一次写入并通知全部计划。
/// </summary>
public sealed partial class PuloniaCombatTeamManagerViewModel : ObservableObject
{
    /// <summary>编辑会话，负责目录存储、引用检查与刷新全部文档。</summary>
    private readonly PuloniaPlanEditingSession _session;

    /// <summary>首次加载后选中的队伍；为空时选中全局默认。</summary>
    private readonly string? _initialTeamId;

    /// <summary>草稿所基于的目录修订，保存时用于发现其他窗口或实例的修改。</summary>
    private long _revision;

    /// <summary>战斗队伍草稿，顺序就是下拉菜单中的顺序。</summary>
    public ObservableCollection<PuloniaCombatTeamItemViewModel> Teams { get; } = [];

    /// <summary>选中的队伍。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand), nameof(DeleteCommand), nameof(SetDefaultCommand))]
    private PuloniaCombatTeamItemViewModel? _selectedTeam;

    /// <summary>是否有未保存的修改。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand))]
    private bool _isDirty;

    /// <summary>目录是否已经读取成功；失败时不能编辑，避免覆盖读不出的文件。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewCommand))]
    private bool _isLoaded;

    /// <summary>最近一次操作结果。</summary>
    [ObservableProperty] private string _message = string.Empty;

    /// <summary>是否选中了队伍。</summary>
    public bool HasSelection => SelectedTeam is not null;

    /// <summary>建立管理窗口的状态，目录在 <see cref="LoadAsync"/> 中读取。</summary>
    /// <param name="session">编辑会话。</param>
    /// <param name="selectTeamId">打开时选中的队伍；为空时选中全局默认。</param>
    public PuloniaCombatTeamManagerViewModel(PuloniaPlanEditingSession session, string? selectTeamId)
    {
        _session = session;
        _initialTeamId = selectTeamId;
    }

    /// <summary>窗口打开时读取最新目录，避免其他实例的修改造成保存冲突。</summary>
    [RelayCommand]
    private Task LoadAsync() => ReloadAsync(_initialTeamId, string.Empty);

    /// <summary>新建一支使用当前队伍、自动选择策略的队伍。</summary>
    [RelayCommand(CanExecute = nameof(IsLoaded))]
    private void New() => Add("新战斗队伍", new CombatSetup());

    /// <summary>复制选中队伍，包含未保存的修改。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate() => Add(SelectedTeam!.Name.Trim() + " 副本", SelectedTeam.Setup.Value);

    /// <summary>从草稿中删除选中队伍；全局默认或仍被计划使用时说明原因。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        if (SelectedTeam is not { } team)
            return;
        if (team.IsDefault)
        {
            Message = "全局默认队伍不能删除，请先把其他队伍设为全局默认。";
            return;
        }
        var usages = _session.GetCombatTeamUsages(team.Id);
        if (usages.Count > 0)
        {
            Message = $"{string.Join("、", usages)} 仍在使用“{team.Name}”，请先改掉后再删除。";
            return;
        }
        var index = Teams.IndexOf(team);
        Teams.Remove(team);
        SelectedTeam = Teams[Math.Min(index, Teams.Count - 1)];
        IsDirty = true;
        Message = $"已移除“{team.Name}”，保存后生效。";
    }

    /// <summary>把选中队伍设为全局默认；任务和计划都没有选择队伍时使用它。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SetDefault()
    {
        foreach (var team in Teams)
            team.IsDefault = ReferenceEquals(team, SelectedTeam);
    }

    /// <summary>校验并一次写入整个目录；失败时保留草稿。</summary>
    [RelayCommand(CanExecute = nameof(IsDirty))]
    private async Task SaveAsync()
    {
        try
        {
            await _session.SaveCombatTeamsAsync(new PuloniaCombatTeamSettings
            {
                Revision = _revision,
                DefaultTeamId = Teams.First(team => team.IsDefault).Id,
                Teams = Teams.Select(team => team.ToTeam()).ToList()
            });
            LoadDraft(SelectedTeam?.Id);
            Message = "已保存。已排队和正在运行的任务不受影响。";
        }
        catch (Exception ex) when (ex is InvalidOperationException or PuloniaTaskValidationException
                                       or IOException or UnauthorizedAccessException)
        {
            Message = "保存失败：" + ex.Message;
        }
    }

    /// <summary>放弃草稿，重新读取已保存的目录。</summary>
    [RelayCommand(CanExecute = nameof(IsDirty))]
    private Task DiscardAsync() => ReloadAsync(SelectedTeam?.Id, "已放弃未保存的修改。");

    /// <summary>关闭窗口前确认；有未保存的修改时询问是否放弃。</summary>
    /// <returns>可以关闭时返回 true。</returns>
    public bool ConfirmClose()
        => !IsDirty || ThemedMessageBox.Question(I18nService.Instance.Translate("战斗队伍有未保存的修改，关闭后将丢失。确定关闭吗？"), I18nService.Instance.Translate("战斗队伍"),
            MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>从存储重新读取目录并重建草稿。</summary>
    private async Task ReloadAsync(string? selectTeamId, string successMessage)
    {
        var failure = await _session.ReloadCombatTeamsAsync();
        // 读取失败时不显示旧目录，保存它可能覆盖用户正在修复的文件
        IsLoaded = failure is null;
        if (failure is null)
            LoadDraft(selectTeamId);
        Message = failure ?? successMessage;
    }

    /// <summary>按会话中的目录重建草稿并选中指定队伍。</summary>
    private void LoadDraft(string? selectTeamId)
    {
        if (_session.CombatTeams is not { } settings)
            return;
        _revision = settings.Revision;
        Teams.Clear();
        foreach (var team in settings.Teams)
            Teams.Add(Track(new PuloniaCombatTeamItemViewModel(team, team.Id == settings.DefaultTeamId, DescribeUsage(team.Id))));
        SelectedTeam = Teams.FirstOrDefault(team => team.Id == selectTeamId) ?? Teams.First(team => team.IsDefault);
        IsDirty = false;
    }

    /// <summary>把新队伍加到草稿末尾并选中，名称重复时追加序号。</summary>
    private void Add(string name, CombatSetup setup)
    {
        var unique = name;
        for (var index = 2; Teams.Any(team => team.Name.Trim() == unique); index++)
            unique = $"{name} {index}";
        var item = Track(new PuloniaCombatTeamItemViewModel(new PuloniaCombatTeam { Name = unique, Setup = setup }, false,
            DescribeUsage(null)));
        Teams.Add(item);
        SelectedTeam = item;
        IsDirty = true;
        Message = $"已添加“{unique}”，保存后可以选用。";
    }

    /// <summary>列出指定了这支队伍的计划和设置方案；使用默认队伍的任务不计入，因为它们随默认设置变化。</summary>
    private string DescribeUsage(string? teamId)
    {
        var usages = teamId is null ? [] : _session.GetCombatTeamUsages(teamId);
        return usages.Count == 0 ? "没有计划或设置方案指定使用此队伍。" : "指定使用此队伍：" + string.Join("、", usages);
    }

    /// <summary>订阅队伍的修改。</summary>
    private PuloniaCombatTeamItemViewModel Track(PuloniaCombatTeamItemViewModel item)
    {
        item.Edited += (_, _) => IsDirty = true;
        return item;
    }
}
