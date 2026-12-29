using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Games;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 标题栏的账号切换器：有多个账号时显示，一行一个账号，同时是全部账号的总览。
/// 切换只改变窗口显示哪个账号，不影响正在运行的任务，见 Docs/design/account-first.md 第 3.3 节。
/// </summary>
public sealed partial class AccountSwitcherViewModel : ObservableObject, IDisposable
{
    /// <summary>展开期间重新读取的间隔，更新进度。</summary>
    private static readonly TimeSpan OpenRefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>账号列表、当前账号与账号占用。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>各账号的游戏。</summary>
    private readonly AccountGameActions _games;

    /// <summary>全部运行，没有打开游戏的账号显示最近一次。</summary>
    private readonly PuloniaRunOverview _runs;

    /// <summary>“管理账号”窗口的入口。</summary>
    private readonly IPuloniaWindowService _windows;

    /// <summary>日志。</summary>
    private readonly ILogger<AccountSwitcherViewModel> _logger;

    /// <summary>合并账号、运行变化和定时器的刷新请求，在 UI 线程逐次执行。</summary>
    private readonly PuloniaCoalescedRefresh _refresh;

    /// <summary>展开期间的定时器。</summary>
    private DispatcherTimer? _timer;

    /// <summary>全部账号，顺序与“管理账号”一致。</summary>
    public ObservableCollection<AccountSwitcherItem> Accounts { get; } = [];

    /// <summary>当前账号；还没有读取过时为 null。</summary>
    [ObservableProperty] private AccountSwitcherItem? _current;

    /// <summary>是否有多个账号；只有一个账号时不显示切换器。</summary>
    [ObservableProperty] private bool _hasMultipleAccounts;

    /// <summary>是否展开。</summary>
    [ObservableProperty] private bool _isOpen;

    /// <summary>刚按游戏里的 UID 自动添加的账号，提示用户可以改名或撤销；没有时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiscovered), nameof(DiscoveredTitle))]
    private PuloniaGenshinAccountProfile? _discovered;

    /// <summary>是否显示“添加了新账号”的提示。</summary>
    public bool HasDiscovered => Discovered is not null;

    /// <summary>“添加了新账号”提示的标题；没有时为空。</summary>
    public string DiscoveredTitle => Discovered is { } account
        ? string.Format(I18nService.Instance.Translate("已添加“{0}”"), account.Name)
        : "";

    /// <summary>添加新账号之前窗口显示的账号，撤销后回到它。</summary>
    private string? _accountBeforeDiscovered;

    /// <summary>
    /// 建立切换器，订阅变化并读取一次。
    /// </summary>
    /// <param name="accounts">账号服务</param>
    /// <param name="games">各账号的游戏</param>
    /// <param name="runs">全部运行</param>
    /// <param name="windows">窗口入口</param>
    /// <param name="logger">日志</param>
    public AccountSwitcherViewModel(IPuloniaAccountService accounts, AccountGameActions games, PuloniaRunOverview runs,
        IPuloniaWindowService windows, ILogger<AccountSwitcherViewModel> logger)
    {
        _accounts = accounts;
        _games = games;
        _runs = runs;
        _windows = windows;
        _logger = logger;
        _refresh = new PuloniaCoalescedRefresh(RefreshAsync, TimeSpan.FromMilliseconds(100));
        _accounts.AccountsChanged += OnChanged;
        _accounts.CurrentAccountChanged += OnChanged;
        _accounts.AccountDiscovered += OnAccountDiscovered;
        _games.Changed += _refresh.Request;
        _refresh.Request();
    }

    /// <summary>解除订阅并停止定时读取。</summary>
    public void Dispose()
    {
        _accounts.AccountsChanged -= OnChanged;
        _accounts.CurrentAccountChanged -= OnChanged;
        _accounts.AccountDiscovered -= OnAccountDiscovered;
        _games.Changed -= _refresh.Request;
        _timer?.Stop();
    }

    /// <summary>账号或当前账号变化（可能来自后台线程），或定时器到点后请求刷新。</summary>
    private void OnChanged(object? sender, EventArgs e) => _refresh.Request();

    /// <summary>在游戏里认出了没见过的账号，已经自动添加；来自后台线程，此时窗口还没有切换过去。</summary>
    private void OnAccountDiscovered(object? sender, PuloniaGenshinAccountProfile account)
    {
        var previous = _accounts.CurrentAccountId;
        ExternalDispatch.RunInBackground(_logger, "提示添加了新账号", () => ExternalDispatch.OnUiAsync(() =>
        {
            _accountBeforeDiscovered = previous;
            Discovered = account;
        }));
    }

    /// <summary>保留新账号，不再提示。</summary>
    [RelayCommand]
    private void KeepDiscovered() => Discovered = null;

    /// <summary>打开“管理账号”，修改新账号的名称。</summary>
    [RelayCommand]
    private void RenameDiscovered()
    {
        if (Discovered is not { } account)
            return;
        Discovered = null;
        _accounts.SelectAccount(account.Id);
        _windows.ShowAccounts();
    }

    /// <summary>撤销添加：窗口回到原来的账号，再删除新账号。</summary>
    [RelayCommand]
    private async Task UndoDiscoveredAsync()
    {
        if (Discovered is not { } account)
            return;
        try
        {
            if (_accounts.CurrentAccountId == account.Id && _accountBeforeDiscovered is { } previous)
                _accounts.SelectAccount(previous);
            await _accounts.DismissDiscoveredAccountAsync(account.Id);
            Discovered = null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ThemedMessageBox.WarningAsync(exception.Message, I18nService.Instance.Translate("没有撤销成功"));
        }
    }

    /// <summary>展开时立即刷新并定时读取，收起后停止。</summary>
    partial void OnIsOpenChanged(bool value)
    {
        if (!value)
        {
            _timer?.Stop();
            return;
        }
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = OpenRefreshInterval };
            _timer.Tick += OnChanged;
        }
        _timer.Start();
        _refresh.Request();
    }

    /// <summary>
    /// 重新读取账号列表与每个账号正在做什么；读取失败时保留上一次的显示。
    /// </summary>
    internal async Task RefreshAsync()
    {
        IReadOnlyList<PuloniaGenshinAccountProfile> accounts;
        IReadOnlyList<PuloniaTaskRunView> runs;
        try
        {
            accounts = (await _accounts.LoadAccountsAsync()).Accounts;
            // 只有一个账号时不显示切换器，不读取运行
            runs = accounts.Count > 1 ? (await _runs.ListAsync()).Runs : [];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "读取账号状态失败，标题栏的账号切换器暂不更新");
            return;
        }

        // 1. 按账号列表的顺序同步各行，已有的行保留，避免展开时闪动
        for (var index = 0; index < accounts.Count; index++)
        {
            var id = accounts[index].Id;
            var existing = Accounts.Select((item, position) => (item, position)).FirstOrDefault(entry => entry.item.Id == id);
            if (existing.item is null)
                Accounts.Insert(index, new AccountSwitcherItem(id));
            else if (existing.position != index)
                Accounts.Move(existing.position, index);
        }
        while (Accounts.Count > accounts.Count)
            Accounts.RemoveAt(Accounts.Count - 1);

        // 2. 名称、头像和正在做什么
        for (var index = 0; index < accounts.Count; index++)
        {
            var item = Accounts[index];
            item.Name = accounts[index].Name;
            item.AvatarBrush = AccountAvatar.GetBrush(index);
            item.IsCurrent = item.Id == _accounts.CurrentAccountId;
            UpdateGame(item, accounts[index].Place, runs);
        }
        Current = Accounts.FirstOrDefault(item => item.IsCurrent) ?? Accounts.FirstOrDefault();
        HasMultipleAccounts = Accounts.Count > 1;
    }

    /// <summary>更新一个账号的游戏状态；没有打开时显示最近一次运行。</summary>
    /// <param name="item">账号</param>
    /// <param name="place">账号所选的地方</param>
    /// <param name="runs">全部运行</param>
    private void UpdateGame(AccountSwitcherItem item, GamePlace place, IReadOnlyList<PuloniaTaskRunView> runs)
    {
        var game = _games.Find(item.Id);
        var status = GameStatusView.Create(game, place);
        item.Place = game is { IsOpen: true } ? game.Place : place;
        item.StatusLevel = status.Level;
        item.Action = status.PrimaryAction;
        if (status.Level != GameStatusLevel.Neutral)
        {
            item.StatusText = game?.Report.Activity is { Total: > 1, Index: > 0 } activity
                ? $"{status.Title} {activity.Index}/{activity.Total}"
                : status.Title;
            return;
        }
        var last = runs.Where(run => run.AccountId == item.Id && run.FinishedAt is not null).MaxBy(run => run.FinishedAt);
        item.StatusText = last?.FinishedAt is { } finished ? $"{PuloniaTaskHistoryText.ShortTime(finished)} · {last.PlanName}" : "还没有运行过";
    }

    /// <summary>展开切换器。</summary>
    [RelayCommand]
    private void Open() => IsOpen = true;

    /// <summary>切换到一个账号并收起；点当前账号时只收起。</summary>
    /// <param name="item">要切换到的账号</param>
    [RelayCommand]
    private void Select(AccountSwitcherItem? item)
    {
        if (item is null)
            return;
        IsOpen = false;
        if (item.Id != _accounts.CurrentAccountId)
            _accounts.SelectAccount(item.Id);
    }

    /// <summary>执行一行右侧的按钮。打开游戏可能要等很久，期间其他账号和“取消”仍能点。</summary>
    /// <param name="item">按钮所在的账号</param>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ExecuteAsync(AccountSwitcherItem? item)
        => item?.Action is { } action ? _games.ExecuteAsync(item.Id, action.Kind) : Task.CompletedTask;

    /// <summary>打开“管理账号”并新建一个账号。</summary>
    [RelayCommand]
    private void AddAccount()
    {
        IsOpen = false;
        _windows.ShowAccounts(addAccount: true);
    }

    /// <summary>打开“管理账号”，选中当前账号。</summary>
    [RelayCommand]
    private void ManageAccounts()
    {
        IsOpen = false;
        _windows.ShowAccounts();
    }
}
