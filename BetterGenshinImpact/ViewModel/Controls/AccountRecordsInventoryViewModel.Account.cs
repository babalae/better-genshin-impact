using System;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.AccountRecords;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Controls;

/// <summary>库存跟随“管理账号”窗口所选账号：页签显示时才读取，隐藏期间只记下账号。</summary>
public partial class AccountRecordsInventoryViewModel
{
    /// <summary>“管理账号”窗口当前所选账号的已保存资料；账号尚未保存时为空。</summary>
    private PuloniaGenshinAccountProfile? _account;

    /// <summary>页签是否正在显示。</summary>
    private bool _isShown;

    /// <summary>切换所选账号，或在账号保存后更新它的名称与 UID；页签正在显示时立即读取。</summary>
    /// <param name="account">已保存的账号资料；尚未保存或没有选中账号时为空</param>
    public void SetAccount(PuloniaGenshinAccountProfile? account)
    {
        _account = account;
        if (_isShown) _ = ResumeAsync(account?.Id);
    }

    /// <summary>页签显示时读取所选账号的库存；账号和文件都没有变化时沿用已有内容（由视图 Loaded 通过 Behaviors 调用）。</summary>
    [RelayCommand]
    private async Task ShowAsync()
    {
        _isShown = true;
        try
        {
            if (AccountId == null) await LoadPreferencesAsync();
            if (_isShown) await ResumeAsync(_account?.Id);
        }
        catch (Exception ex) { Status = $"库存读取失败：{AccountRecordsErrorMessages.Describe(ex)}"; }
    }

    /// <summary>页签隐藏后不再随账号切换读取（由视图 Unloaded 通过 Behaviors 调用）。</summary>
    [RelayCommand]
    private void Hide() => _isShown = false;
}
