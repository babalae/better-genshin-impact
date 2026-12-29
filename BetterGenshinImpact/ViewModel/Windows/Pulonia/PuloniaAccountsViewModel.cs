using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Controls;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// “管理账号”窗口：左侧是账号列表（显示每个账号正在哪里做什么），右侧是所选账号的资料、自动切换、路线 CD、首领领奖与库存。
/// 资料与自动切换是草稿，“保存”一次保存整个目录（带凭据草稿、检查修订）；删除账号确认后立即保存。
/// 路线 CD、首领领奖与库存按所选账号保存，不属于草稿，见 PuloniaAccountsViewModel.Progress.cs；
/// 读取 UID、采集图片与测试切换等游戏操作见 PuloniaAccountsViewModel.Game.cs。
/// 视图模型随程序存在，窗口每次打开时重新读取，关闭时放弃未保存的修改（先确认）。
/// </summary>
public partial class PuloniaAccountsViewModel : ObservableObject
{
    /// <summary>账号目录、账号占用与删除检查的应用服务。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>账号图片的存储入口（导入图片时新建文件）。</summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>页面导航，用于跳转到任务计划页与新一条龙页；测试直接构造时为空。</summary>
    private readonly INavigationService? _navigation;

    /// <summary>窗口所在的 UI 线程；账号服务的事件可能来自后台线程。</summary>
    private readonly Dispatcher _dispatcher;

    /// <summary>上次读取或保存的账号目录：保存时按它的修订检查冲突，放弃修改时用它恢复草稿。</summary>
    private PuloniaGenshinAccountSettings _saved = new();

    /// <summary>是否已经成功读取过账号目录。</summary>
    private bool _loaded;

    /// <summary>窗口是否打开；只在打开期间响应账号变化事件。</summary>
    private bool _isActive;

    /// <summary>最近一次保存成功时的凭据警告；没有警告时为 null，删除账号后的说明据此补充。</summary>
    private string? _lastSaveWarning;

    /// <summary>账号目录草稿，顺序即界面显示顺序。</summary>
    public ObservableCollection<PuloniaAccountItemViewModel> Accounts { get; } = [];

    /// <summary>当前查看与编辑的账号。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestSwitchHint))]
    private PuloniaAccountItemViewModel? _selectedAccount;

    /// <summary>右侧详情当前页签：0 为资料，1 为自动切换，2 为路线 CD，3 为首领领奖，4 为库存。</summary>
    [ObservableProperty] private int _selectedDetailTabIndex;

    /// <summary>最近一次操作的结果说明。</summary>
    [ObservableProperty] private string _message = "";

    /// <summary>读写或游戏操作进行中，期间禁止编辑和其他操作。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _isBusy;

    /// <summary>
    /// 建立“管理账号”窗口的视图模型；构造过程不读写文件。
    /// </summary>
    /// <param name="accounts">账号应用服务</param>
    /// <param name="store">Pulonia 存储，用于新建账号图片</param>
    /// <param name="coordinator">游戏输入租约，用于读取 UID、采集图片和测试切换</param>
    /// <param name="switcher">账号切换、UID 读取与图片采集</param>
    /// <param name="session">编辑会话：路线 CD 与首领领奖页签读取计划与账号进度</param>
    /// <param name="inventory">“库存”页签的视图模型；测试直接构造时为空</param>
    /// <param name="navigation">页面导航，用于跳转到任务计划页与新一条龙页；测试直接构造时为空</param>
    /// <param name="runOverview">跨实例运行视图，读取账号正在做什么和最近一次运行；为空时不显示</param>
    /// <param name="windows">窗口入口，跳转到计划时把主窗口显示到最前；测试直接构造时为空</param>
    public PuloniaAccountsViewModel(IPuloniaAccountService accounts, PuloniaTaskStore store,
        PuloniaGameTaskCoordinator coordinator, IPuloniaGenshinAccountSwitcher switcher, PuloniaPlanEditingSession session,
        AccountRecordsInventoryViewModel? inventory = null, INavigationService? navigation = null,
        PuloniaRunOverview? runOverview = null, IPuloniaWindowService? windows = null)
    {
        _accounts = accounts;
        _store = store;
        _coordinator = coordinator;
        _switcher = switcher;
        Inventory = inventory;
        _navigation = navigation;
        _session = session;
        _runOverview = runOverview;
        _windows = windows;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        // 路线 CD 与首领领奖只看所选账号；选中账号之前列表为空
        RouteCooldowns = new PuloniaRouteCooldownOverviewViewModel(session);
        BossRewards = new PuloniaBossRewardOverviewViewModel(session);
        Accounts.CollectionChanged += (_, _) => OnAccountListChanged();
    }

    /// <summary>是否允许编辑。</summary>
    public bool CanEdit => !IsBusy;

    /// <summary>只有一个账号时收起列表，直接显示该账号的详情。</summary>
    public bool IsSingleAccount => Accounts.Count <= 1;

    /// <summary>是否显示左侧账号列表。</summary>
    public bool ShowAccountList => !IsSingleAccount;

    /// <summary>草稿是否与已保存的目录不同：调整了顺序、新增了账号或修改了任一账号。</summary>
    public bool HasUnsavedChanges => !Accounts.Select(account => account.Id).SequenceEqual(_saved.Accounts.Select(account => account.Id))
                                     || Accounts.Any(account => account.IsDirty);

    /// <summary>服务器时区选项，与触发器使用同一组取值。</summary>
    public IReadOnlyDictionary<PuloniaTaskServerTimeZone, string> ServerTimeZones { get; } = new Dictionary<PuloniaTaskServerTimeZone, string>
    {
        [PuloniaTaskServerTimeZone.UtcPlus8] = "国服 / 亚服 / 港澳台（UTC+8）",
        [PuloniaTaskServerTimeZone.Europe] = "欧服（UTC+1）",
        [PuloniaTaskServerTimeZone.America] = "美服（UTC-5）"
    };

    /// <summary>登录方式的中文选项。</summary>
    public IReadOnlyDictionary<PuloniaGenshinAccountLoginMode, string> LoginModes { get; } = new Dictionary<PuloniaGenshinAccountLoginMode, string>
    {
        [PuloniaGenshinAccountLoginMode.Automatic] = "自动（依次尝试图片、列表文字、密码）",
        [PuloniaGenshinAccountLoginMode.Image] = "账号图片",
        [PuloniaGenshinAccountLoginMode.ListText] = "列表文字",
        [PuloniaGenshinAccountLoginMode.Password] = "账号密码"
    };

    /// <summary>窗口打开（视图 Loaded）：订阅账号变化并重新读取目录。</summary>
    [RelayCommand]
    internal async Task OpenAsync()
    {
        if (!_isActive)
        {
            _isActive = true;
            // 上一次打开时的操作结果已经过时
            Message = "";
            _accounts.AccountsChanged += OnAccountsChanged;
            // 账号正在做什么和最近一次运行：随账号目录读取，窗口打开期间再定时读取
            StartRunWatch();
        }
        await LoadAsync(force: false);
        // 打开窗口前记下的请求：账号列表就绪后选中账号并切到对应页签
        ApplyProfileRequest();
        ApplyRouteCooldownRequest();
        // 指定了账号的计划可能已在计划页面或其他实例中变化
        await RefreshPlanUsagesAsync();
    }

    /// <summary>窗口关闭：停止响应账号变化与定时读取。</summary>
    [RelayCommand]
    internal void Close()
    {
        if (!_isActive)
            return;
        _isActive = false;
        _accounts.AccountsChanged -= OnAccountsChanged;
        StopRunWatch();
    }

    /// <summary>
    /// 关闭窗口前确认：有未保存的修改时询问是否放弃，放弃后恢复为已保存的资料；进行中的游戏操作随窗口关闭取消。
    /// </summary>
    /// <returns>可以关闭时返回 true。</returns>
    public bool ConfirmClose()
    {
        if (HasUnsavedChanges)
        {
            // 正在保存时先不关闭，避免丢掉还没写完的草稿；保存很快完成
            if (IsBusy && !IsGameOperationRunning)
                return false;
            if (ThemedMessageBox.Question(I18nService.Instance.Translate("有未保存的修改，关闭后将丢失。确定关闭吗？"), I18nService.Instance.Translate("账号"),
                    MessageBoxButton.YesNo, MessageBoxResult.No) != MessageBoxResult.Yes)
                return false;
            ApplyDirectory(_saved);
        }
        _operation?.Cancel();
        return true;
    }

    /// <summary>
    /// 读取账号目录。
    /// </summary>
    /// <param name="force">为 true 时放弃草稿，用磁盘内容替换；为 false 时有未保存的修改则保留草稿</param>
    internal async Task LoadAsync(bool force)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            await LoadCoreAsync(force);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>读取的实际步骤；调用方负责忙碌状态。</summary>
    /// <param name="force">是否放弃草稿</param>
    private async Task LoadCoreAsync(bool force)
    {
        try
        {
            // 1. 账号目录：修订未变时保留现有草稿；有未保存的修改时不替换，避免丢失用户输入
            var settings = await _accounts.LoadAccountsAsync();
            if (force || !_loaded || (!HasUnsavedChanges && settings.Revision != _saved.Revision))
                ApplyDirectory(settings);
            else if (HasUnsavedChanges && settings.Revision != _saved.Revision)
                Message = "账号已在其他地方修改，现在的修改不能直接保存；可以先“放弃修改”再查看最新内容。";
            _loaded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Message = "账号读取失败：" + ex.Message;
        }
        // 2. 每个账号正在做什么和最近一次运行
        await RefreshRunsAsync();
    }

    /// <summary>用读取或保存得到的目录重建草稿列表，尽量保留原来的选中账号。</summary>
    /// <param name="settings">已保存的账号目录</param>
    private void ApplyDirectory(PuloniaGenshinAccountSettings settings)
    {
        var selectedId = SelectedAccount?.Id;
        foreach (var item in Accounts)
        {
            item.PropertyChanged -= OnAccountPropertyChanged;
            item.ClearCredentialDraft();
        }
        Accounts.Clear();
        foreach (var account in settings.Accounts)
            Accounts.Add(Attach(new PuloniaAccountItemViewModel(account)));
        _saved = settings;
        SelectedAccount = Accounts.FirstOrDefault(item => item.Id == selectedId) ?? Accounts.FirstOrDefault();
        NotifyDirtyChanged();
    }

    /// <summary>订阅草稿变化，用于更新未保存状态与命令。</summary>
    /// <param name="item">账号草稿</param>
    private PuloniaAccountItemViewModel Attach(PuloniaAccountItemViewModel item)
    {
        item.PropertyChanged += OnAccountPropertyChanged;
        return item;
    }

    /// <summary>添加一份尚未保存的账号：名称不与已有账号重复，服务器时区取通用配置。</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddAccount()
    {
        var names = Accounts.Select(item => item.Name.Trim()).ToHashSet(StringComparer.Ordinal);
        var name = "新账号";
        for (var index = 2; names.Contains(name); index++)
            name = $"新账号 {index}";
        var account = new PuloniaGenshinAccountProfile { Name = name, ServerTimeZone = PuloniaServerTime.GetDefaultServerTimeZone() };
        var item = Attach(new PuloniaAccountItemViewModel(account, isSaved: false));
        Accounts.Add(item);
        SelectedAccount = item;
        SelectedDetailTabIndex = ProfileTabIndex;
        Message = "填写新账号的名称和 UID，然后保存。";
    }

    /// <summary>所选账号能否上移。</summary>
    private bool CanMoveUp() => CanEdit && SelectedAccount is { } account && Accounts.IndexOf(account) > 0;

    /// <summary>把所选账号上移一位，保存后生效。</summary>
    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => MoveSelected(-1);

    /// <summary>所选账号能否下移。</summary>
    private bool CanMoveDown() => CanEdit && SelectedAccount is { } account && Accounts.IndexOf(account) is var index
                                  && index >= 0 && index < Accounts.Count - 1;

    /// <summary>把所选账号下移一位，保存后生效。</summary>
    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => MoveSelected(1);

    /// <summary>移动所选账号并保持选中。</summary>
    /// <param name="offset">移动的位数，负数为上移</param>
    private void MoveSelected(int offset)
    {
        if (SelectedAccount is not { } account)
            return;
        var index = Accounts.IndexOf(account);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= Accounts.Count)
            return;
        Accounts.Move(index, target);
        SelectedAccount = account;
        Message = "";
    }

    /// <summary>所选账号能否删除：目录中只剩一个账号时不能删除。</summary>
    private bool CanDeleteAccount() => CanEdit && SelectedAccount is not null && Accounts.Count > 1;

    /// <summary>
    /// 删除所选账号：先检查是否仍被计划指定或正在运行，有阻碍时说明原因；
    /// 可删时确认，然后立即保存目录（一并删除凭据和不再被引用的账号图片）。尚未保存的新账号直接从草稿移除。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteAccount))]
    private async Task DeleteAccountAsync()
    {
        if (SelectedAccount is not { } account || Accounts.Count <= 1 || IsBusy)
            return;
        // 1. 尚未保存的新账号不会被任何计划或实例引用，直接从草稿移除
        if (account.Saved is null)
        {
            RemoveFromDraft(account);
            Message = $"已移除尚未保存的账号“{account.Name}”。";
            return;
        }
        IsBusy = true;
        try
        {
            // 2. 检查已保存的引用；有阻碍时说明原因，不删除
            if (await _accounts.CheckAccountRemovalAsync(account.Id) is { } blocker)
            {
                Message = "不能删除账号：" + blocker;
                await ThemedMessageBox.WarningAsync(blocker, I18nService.Instance.Translate("不能删除账号"));
                return;
            }
            // 3. 确认后从草稿移除并立即保存整个目录；保存失败时恢复原位置
            var othersDirty = Accounts.Where(item => !ReferenceEquals(item, account)).Any(item => item.IsDirty)
                              || !Accounts.Where(item => !ReferenceEquals(item, account)).Select(item => item.Id)
                                  .SequenceEqual(_saved.Accounts.Select(item => item.Id).Where(id => id != account.Id));
            // 列出这个账号实际会被删除的数据（统筹设计 4.1）；读取失败时退回类别说明
            string dataText;
            try
            {
                var items = (await _accounts.DescribeAccountRemovalAsync(account.Id)).Describe();
                dataText = items.Count == 0
                    ? "这个账号没有保存登录凭据、账号图片、路线 CD 完成记录、首领领奖次数或库存记录。"
                    : "将一并删除：\n" + string.Join("\n", items.Select(item => "• " + item));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                dataText = "将一并删除它保存的登录凭据和账号图片，以及该账号的路线 CD 完成记录、首领领奖次数和库存记录"
                           + $"（未能读取具体数据：{ex.Message}）。";
            }
            var confirm = $"删除账号“{account.Name}”？\n\n{dataText}\n\n删除后不能撤销。"
                          + (othersDirty ? "\n其他未保存的修改会一并保存。" : "");
            if (await ThemedMessageBox.ShowAsync(confirm, I18nService.Instance.Translate("删除账号"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            var index = Accounts.IndexOf(account);
            RemoveFromDraft(account);
            if (await SaveCoreAsync())
            {
                // 凭据未能处理时，保留保存结果中的说明
                Message = _lastSaveWarning is { } warning
                    ? $"已删除账号“{account.Name}”，但{warning}"
                    : $"已删除账号“{account.Name}”。";
                return;
            }
            // 保存失败（例如修订冲突后放弃了重新读取）：账号仍在目录中，放回原位置
            if (!Accounts.Any(item => item.Id == account.Id))
            {
                Accounts.Insert(Math.Min(index, Accounts.Count), Attach(account));
                SelectedAccount = account;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Message = "未删除：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>从草稿中移除账号并选中相邻账号。</summary>
    /// <param name="account">要移除的账号草稿</param>
    private void RemoveFromDraft(PuloniaAccountItemViewModel account)
    {
        var index = Accounts.IndexOf(account);
        account.PropertyChanged -= OnAccountPropertyChanged;
        account.ClearCredentialDraft();
        Accounts.Remove(account);
        SelectedAccount = Accounts.Count == 0 ? null : Accounts[Math.Clamp(index, 0, Accounts.Count - 1)];
    }

    /// <summary>是否有可保存的修改。</summary>
    private bool CanSave() => CanEdit && HasUnsavedChanges;

    /// <summary>保存整个账号目录与本次填写的凭据。</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try { await SaveCoreAsync(); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// 校验后保存整个目录；存储层先保存目录，成功后再写入本次填写的凭据（目标名按账号固定、同名覆盖），
    /// 并删除被移除账号或改用无密码登录方式的账号的旧凭据。修订冲突时提示重新读取。调用方负责忙碌状态。
    /// </summary>
    /// <returns>是否保存成功</returns>
    private async Task<bool> SaveCoreAsync()
    {
        var settings = new PuloniaGenshinAccountSettings
        {
            Revision = _saved.Revision,
            Accounts = Accounts.Select(item => item.ToProfile()).ToList()
        };
        var credentials = Accounts.Where(item => item.HasCredentialDraft)
            .ToDictionary(item => item.Id, item => (item.LoginUsername, item.LoginPassword), StringComparer.Ordinal);
        _lastSaveWarning = null;
        try
        {
            var result = await _accounts.SaveAccountsAsync(settings, credentials);
            _saved = result.Settings;
            // 凭据引用由存储层按草稿和登录方式确定；凭据未全部写入时保留密码草稿，用户可直接再次保存重试。
            var keepCredentials = result.CredentialError is not null;
            foreach (var item in Accounts)
                item.MarkSaved(result.Settings.Accounts.Single(saved => saved.Id == item.Id), keepCredentials);
            NotifyDirtyChanged();
            // 凭据写入失败不回滚目录，一并显示在消息里
            _lastSaveWarning = result.CredentialError;
            // 添加账号保存后才能记录库存，名称与 UID 也可能变化
            SyncInventoryAccount();
            Message = _lastSaveWarning is { } warning ? "已保存，但" + warning : "已保存。";
            // 新增的账号保存后才有最近一次运行与指定的计划
            _ = RefreshPlanUsagesAsync();
            _ = RefreshRunsAsync();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!await IsRevisionConflictAsync())
            {
                Message = "未保存：" + ex.Message;
                return false;
            }
            // 修订冲突：其他实例已保存账号目录，这里的草稿基于旧内容，不能覆盖
            Message = "未保存：账号已在其他地方修改。";
            if (await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("账号已在其他地方修改，现在的修改不能直接保存。\n\n要重新读取最新的账号吗？未保存的修改会丢失。"),
                    I18nService.Instance.Translate("账号已变更"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                await LoadCoreAsync(force: true);
                Message = "已重新读取最新的账号，请重新修改后保存。";
            }
            return false;
        }
    }

    /// <summary>保存失败后判断是否因为修订冲突：磁盘上的修订与草稿的基准不同。</summary>
    private async Task<bool> IsRevisionConflictAsync()
    {
        try { return (await _accounts.LoadAccountsAsync()).Revision != _saved.Revision; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    /// <summary>是否可以放弃修改。</summary>
    private bool CanDiscardChanges() => CanEdit && HasUnsavedChanges;

    /// <summary>确认后放弃未保存的修改，重新读取账号目录。</summary>
    [RelayCommand(CanExecute = nameof(CanDiscardChanges))]
    private async Task DiscardChangesAsync()
    {
        if (await ThemedMessageBox.QuestionAsync(I18nService.Instance.Translate("放弃全部未保存的修改？"), I18nService.Instance.Translate("放弃修改")) != MessageBoxResult.Yes)
            return;
        await LoadAsync(force: true);
        Message = "";
    }

    /// <summary>账号目录在本进程保存后重新读取（只在窗口打开且空闲时）；修订未变时保留草稿。</summary>
    private void OnAccountsChanged(object? sender, EventArgs e)
        => _dispatcher.InvokeAsync(() =>
        {
            if (_isActive && !IsBusy)
                _ = LoadAsync(force: false);
        });

    /// <summary>草稿属性变化后更新未保存状态与命令。</summary>
    private void OnAccountPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PuloniaAccountItemViewModel.IsDirty) or null)
            NotifyDirtyChanged();
        if (ReferenceEquals(sender, SelectedAccount) && e.PropertyName == nameof(PuloniaAccountItemViewModel.ImagePath))
            RefreshAccountImage();
    }

    /// <summary>账号增删或调整顺序后更新列表显示方式与命令。</summary>
    private void OnAccountListChanged()
    {
        OnPropertyChanged(nameof(IsSingleAccount));
        OnPropertyChanged(nameof(ShowAccountList));
        for (var index = 0; index < Accounts.Count; index++)
            Accounts[index].AvatarBrush = AccountAvatar.GetBrush(index);
        NotifyDirtyChanged();
    }

    /// <summary>未保存状态变化后通知界面与命令。</summary>
    private void NotifyDirtyChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        NotifyCommands();
    }

    /// <summary>选中账号变化后更新命令，路线 CD、首领领奖与库存页签随之改为该账号，并重新读取指定了该账号的计划与账号图片。</summary>
    partial void OnSelectedAccountChanged(PuloniaAccountItemViewModel? value)
    {
        IsCopyOpen = false;
        NotifyCommands();
        SyncProgressAccount(value);
        RefreshAccountImage();
        _ = RefreshPlanUsagesAsync();
    }

    /// <summary>忙碌状态变化后更新命令。</summary>
    partial void OnIsBusyChanged(bool value) => NotifyCommands();

    /// <summary>通知源生成命令重新计算可执行状态。</summary>
    private void NotifyCommands()
    {
        AddAccountCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        DeleteAccountCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DiscardChangesCommand.NotifyCanExecuteChanged();
        OpenCopyCommand.NotifyCanExecuteChanged();
        NotifyGameCommands();
    }
}
