using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.ViewModel.Games;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// “开始”旁边的箭头：改为其他账号，或为多个账号运行。任务计划页和新一条龙页共用；只有一个账号时不显示。
/// </summary>
public sealed partial class PuloniaPlanStartViewModel : ObservableObject
{
    /// <summary>编辑会话，提供账号列表。</summary>
    private readonly PuloniaPlanEditingSession _session;

    /// <summary>为所选账号开始运行页面当前的计划。</summary>
    private readonly Func<IReadOnlyList<string>, PuloniaAccountRunMode, Task> _start;

    /// <summary>为谁运行。</summary>
    public AccountRunSelectionViewModel Selection { get; } = new();

    /// <summary>弹出层是否展开。</summary>
    [ObservableProperty] private bool _isOpen;

    /// <summary>会怎么运行。</summary>
    [ObservableProperty] private IReadOnlyList<AccountRunStep> _steps = [];

    /// <summary>
    /// 建立“开始”的账号选择。
    /// </summary>
    /// <param name="session">编辑会话</param>
    /// <param name="start">为所选账号开始运行</param>
    public PuloniaPlanStartViewModel(PuloniaPlanEditingSession session, Func<IReadOnlyList<string>, PuloniaAccountRunMode, Task> start)
    {
        _session = session;
        _start = start;
        Selection.Changed += OnSelectionChanged;
    }

    /// <summary>
    /// 重新读取账号列表。选过多个账号时保留选择，否则为当前账号。
    /// </summary>
    public async Task RefreshAsync()
    {
        try
        {
            var accounts = (await _session.LoadAccountDirectoryAsync()).Accounts;
            Selection.Load(accounts, Selection.HasMultipleSelected ? Selection.SelectedIds.ToArray() : [_session.AccountService.CurrentAccountId],
                Selection.Mode);
            OnSelectionChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 账号列表读不出时仍能用“开始”为当前账号运行
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    /// <summary>展开弹出层。</summary>
    [RelayCommand]
    private async Task OpenAsync()
    {
        await RefreshAsync();
        IsOpen = true;
    }

    /// <summary>是否选了账号。</summary>
    private bool CanStart() => Selection.SelectedIds.Count > 0;

    /// <summary>为所选账号开始运行。</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync()
    {
        IsOpen = false;
        return _start(Selection.SelectedIds.ToArray(), Selection.Mode);
    }

    /// <summary>选择变化后更新说明。</summary>
    private void OnSelectionChanged()
    {
        // 只选一个账号时“开始”的含义已经清楚
        Steps = Selection.HasMultipleSelected ? Selection.DescribeSteps("现在") : [];
        StartCommand.NotifyCanExecuteChanged();
    }
}
