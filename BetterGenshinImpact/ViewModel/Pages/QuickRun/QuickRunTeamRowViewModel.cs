using System.ComponentModel;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>队伍总览中的一行：一个用途和它使用的队伍，选择后立即保存。</summary>
public sealed partial class QuickRunTeamRowViewModel : ObservableObject
{
    /// <summary>所属总览，负责保存和刷新。</summary>
    private readonly QuickRunTeamOverviewViewModel _owner;

    /// <summary>用途名称。</summary>
    public string Title { get; }

    /// <summary>用途说明。</summary>
    public string Description { get; }

    /// <summary>用在哪里。</summary>
    public QuickRunTeamPurpose Purpose { get; }

    /// <summary>特定角色要求；不是特定角色时为 None。</summary>
    public QuickRunNeeds Character { get; }

    /// <summary>队伍选择。</summary>
    [ObservableProperty] private QuickRunTeamPickerViewModel _team;

    /// <summary>建立一行。</summary>
    /// <param name="owner">所属总览。</param>
    /// <param name="title">用途名称。</param>
    /// <param name="description">用途说明。</param>
    /// <param name="purpose">用在哪里。</param>
    /// <param name="character">特定角色要求。</param>
    public QuickRunTeamRowViewModel(QuickRunTeamOverviewViewModel owner, string title, string description, QuickRunTeamPurpose purpose,
        QuickRunNeeds character = QuickRunNeeds.None)
    {
        _owner = owner;
        Title = title;
        Description = description;
        Purpose = purpose;
        Character = character;
        _team = owner.CreatePicker(this);
        _team.PropertyChanged += OnTeamPropertyChanged;
    }

    /// <summary>使用刚填写的游戏内队伍名。</summary>
    [RelayCommand]
    private Task SavePartyAsync() => _owner.SaveAsync(this);

    /// <summary>重新列出队伍；正在填写队伍名时保留输入。</summary>
    public void Reload()
    {
        if (Team.IsEnteringName && Team.PartyName.Length > 0) return;
        Team.PropertyChanged -= OnTeamPropertyChanged;
        Team = _owner.CreatePicker(this);
        Team.PropertyChanged += OnTeamPropertyChanged;
    }

    /// <summary>选择已有队伍立即保存；填写队伍名要等用户点“使用这支队伍”。</summary>
    private void OnTeamPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuickRunTeamPickerViewModel.Selected) && Team is { Selected: not null, IsEnteringName: false })
            _ = _owner.SaveAsync(this);
    }
}
