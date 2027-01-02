using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// “为谁运行”：选择一个或多个账号，以及同时还是依次运行。手动开始和定时共用，两处的规则和说明相同。
/// </summary>
public sealed partial class AccountRunSelectionViewModel : ObservableObject
{
    /// <summary>选中的账号 ID，按选择的先后排列。</summary>
    private readonly List<string> _selectedIds = [];

    /// <summary>可以选择的账号，顺序与账号列表一致；还没有读取账号列表时为空。</summary>
    public IReadOnlyList<AccountRunOption> Accounts { get; private set; } = [];

    /// <summary>多个账号的先后关系。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsParallel))]
    [NotifyPropertyChangedFor(nameof(IsSequential))]
    private PuloniaAccountRunMode _mode;

    /// <summary>选择或先后关系变化。</summary>
    public event Action? Changed;

    /// <summary>选中的账号 ID，按选择的先后排列。</summary>
    public IReadOnlyList<string> SelectedIds => _selectedIds;

    /// <summary>是否有多个账号可选；只有一个账号时不需要选择。</summary>
    public bool HasMultipleAccounts => Accounts.Count > 1;

    /// <summary>是否选了多个账号，需要决定先后关系。</summary>
    public bool HasMultipleSelected => _selectedIds.Count > 1;

    /// <summary>是否同时运行。</summary>
    public bool IsParallel
    {
        get => Mode == PuloniaAccountRunMode.Parallel;
        set => SetMode(value, PuloniaAccountRunMode.Parallel);
    }

    /// <summary>是否依次运行。</summary>
    public bool IsSequential
    {
        get => Mode == PuloniaAccountRunMode.Sequential;
        set => SetMode(value, PuloniaAccountRunMode.Sequential);
    }

    /// <summary>
    /// 载入账号列表和已有的选择；已经删除的账号不再选中。
    /// </summary>
    /// <param name="accounts">账号列表；还没有读取时为空，此时只保留选择</param>
    /// <param name="selected">选中的账号 ID，按运行顺序排列</param>
    /// <param name="mode">多个账号的先后关系</param>
    public void Load(IReadOnlyList<PuloniaGenshinAccountProfile> accounts, IReadOnlyList<string> selected, PuloniaAccountRunMode mode)
    {
        var ids = selected.Where(id => accounts.Count == 0 || accounts.Any(account => account.Id == id)).ToArray();
        _selectedIds.Clear();
        _selectedIds.AddRange(ids);
        Accounts = accounts.Select((account, index) => new AccountRunOption(account.Id, account.Name, account.Place, AccountAvatar.GetBrush(index))
        {
            IsSelected = ids.Contains(account.Id)
        }).ToArray();
        Mode = mode;
        OnPropertyChanged(nameof(Accounts));
        OnPropertyChanged(nameof(HasMultipleAccounts));
        OnPropertyChanged(nameof(HasMultipleSelected));
    }

    /// <summary>
    /// 说明会怎么运行：谁先开始、在哪里、谁做完后轮到谁。
    /// </summary>
    /// <param name="start">最早开始的时间或条件，例如“04:05”</param>
    /// <returns>按发生的先后排列</returns>
    public IReadOnlyList<AccountRunStep> DescribeSteps(string start)
    {
        var first = new List<AccountRunStep>();
        var later = new List<AccountRunStep>();
        var lastInPlace = new Dictionary<string, AccountRunOption>(StringComparer.Ordinal);
        AccountRunOption? previous = null;
        foreach (var account in _selectedIds.Select(id => Accounts.FirstOrDefault(item => item.Id == id)).OfType<AccountRunOption>())
        {
            // 网页版云原神每个账号各开一个，本机和桌面分身同时只能登录一个账号
            var slot = account.Place == GamePlace.Cloud ? account.Id : account.Place.ToString();
            var occupant = lastInPlace.GetValueOrDefault(slot);
            var after = Mode == PuloniaAccountRunMode.Sequential ? previous : occupant;
            var place = GamePlaceText.GetName(account.Place);
            var text = occupant is not null ? string.Format(T("{0}切换到{1}，接着做"), place, account.Name)
                : after is null && first.Count > 0 ? string.Format(T("在{0}同时开始"), place)
                : string.Format(T("在{0}开始，没打开会自动打开"), place);
            if (after is null)
            {
                first.Add(new AccountRunStep(first.Count == 0 ? start : "", account, text));
            }
            else
            {
                later.Add(new AccountRunStep(string.Format(T("{0}做完后"), after.Name), account, text));
            }

            lastInPlace[slot] = previous = account;
        }

        return [.. first, .. later];
    }

    /// <summary>选中或取消一个账号；新选中的排在最后。</summary>
    /// <param name="account">被点击的账号</param>
    [RelayCommand]
    private void Toggle(AccountRunOption account)
    {
        account.IsSelected = !_selectedIds.Remove(account.Id);
        if (account.IsSelected)
        {
            _selectedIds.Add(account.Id);
        }

        OnPropertyChanged(nameof(HasMultipleSelected));
        Changed?.Invoke();
    }

    /// <summary>点选一种先后关系；单选按钮取消选中时不处理。</summary>
    private void SetMode(bool isSelected, PuloniaAccountRunMode mode)
    {
        if (!isSelected || Mode == mode)
        {
            return;
        }

        Mode = mode;
        Changed?.Invoke();
    }

    /// <summary>翻译界面文字。</summary>
    private static string T(string text) => I18nService.Instance.Translate(text);
}

/// <summary>
/// “为谁运行”中的一个账号。
/// </summary>
/// <param name="id">账号 ID</param>
/// <param name="name">账号名称</param>
/// <param name="place">在哪里玩</param>
/// <param name="avatarBrush">头像底色</param>
public sealed partial class AccountRunOption(string id, string name, GamePlace place, Brush avatarBrush) : ObservableObject
{
    /// <summary>账号 ID。</summary>
    public string Id { get; } = id;

    /// <summary>账号名称。</summary>
    public string Name { get; } = name;

    /// <summary>在哪里玩。</summary>
    public GamePlace Place { get; } = place;

    /// <summary>在哪里玩的名称。</summary>
    public string PlaceName { get; } = GamePlaceText.GetName(place);

    /// <summary>在哪里玩的图标。</summary>
    public SymbolRegular PlaceIcon { get; } = GamePlaceText.GetIcon(place);

    /// <summary>头像底色。</summary>
    public Brush AvatarBrush { get; } = avatarBrush;

    /// <summary>头像中的文字。</summary>
    public string AvatarText { get; } = AccountAvatar.GetText(name);

    /// <summary>是否选中。</summary>
    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// “会怎么运行”中的一行。
/// </summary>
/// <param name="When">什么时候；与上一行同时时为空</param>
/// <param name="Account">哪个账号；与具体账号无关时为 null</param>
/// <param name="Text">做什么</param>
public sealed record AccountRunStep(string When, AccountRunOption? Account, string Text);
