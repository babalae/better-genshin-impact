using BetterGenshinImpact.Service.I18n;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace BetterGenshinImpact.ViewModel.Controls;

/// <summary>所选账号库存的 JSON 导入与导出、清空，以及各账号共用设置的恢复。</summary>
public partial class AccountRecordsInventoryViewModel
{
    /// <summary>列宽恢复信号，不影响排序和库存内容。</summary>
    [ObservableProperty] private int _columnWidthResetVersion;

    /// <summary>通知表格恢复 XAML 中定义的初始列宽。</summary>
    [RelayCommand]
    private void ResetColumnWidths() => ColumnWidthResetVersion++;

    /// <summary>从 JSON 文件导入所选账号的当前库存；关闭窗口后完整重新读取。</summary>
    [RelayCommand]
    private async Task Import()
    {
        if (_account is not { } account || AccountId != account.Id) return;
        var import = new AccountRecordsImportViewModel(_store, account);
        new AccountRecordsImportDialog(import) { Owner = WindowHelper.GetDialogOwner() }.ShowDialog();
        // 导入可能部分成功；写入过就完整读取，不依赖文件时间判断
        if (!import.HasWritten) return;
        if (AccountId == account.Id) await SelectAccountAsync(account.Id);
        if (import is { CompletionSummary: { } summary, HasImportErrors: false }) _ = ShowImportSummaryAsync(summary);
    }

    /// <summary>导出所选账号的当前库存；完整写入临时文件后替换目标。</summary>
    [RelayCommand]
    private async Task Export()
    {
        if (_account is not { } account || AccountId != account.Id) return;
        if (account.Uid is not { } uid || !InventoryStore.IsValidUid(uid))
        {
            await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("导出文件按 UID 标识账号，请先在“资料”中填写这个账号的 UID 并保存。"), I18nService.Instance.Translate("导出库存"), MessageBoxButton.OK);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = I18nService.Instance.Translate("导出当前库存"), Filter = "库存 JSON|*.json", DefaultExt = ".json", AddExtension = true,
            FileName = $"Inventory-{uid}-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (dialog.ShowDialog() != true) return;
        string? temporary = null;
        try
        {
            var package = await _store.ExportInventoryAsync(account.Id, uid);
            temporary = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temporary, package.ToString(Formatting.Indented), new UTF8Encoding(false));
            File.Move(temporary, dialog.FileName, true);
            await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("当前库存已导出。文件保留原记录时间与来源，不包含异常、快照或图标。"), I18nService.Instance.Translate("导出完成"), MessageBoxButton.OK);
        }
        catch (Exception ex) { await ThemedMessageBox.ShowAsync(AccountRecordsErrorMessages.Describe(ex), I18nService.Instance.Translate("导出失败"), MessageBoxButton.OK); }
        finally { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>确认后清空所选账号的库存、异常、事件和快照。</summary>
    [RelayCommand]
    private async Task Clear()
    {
        if (_account is not { } account || AccountId != account.Id) return;
        if (await ThemedMessageBox.ShowAsync(string.Format(I18nService.Instance.Translate("确定清空账号“{0}”的库存、异常、事件和库存快照？此操作不可撤销。"), account.Name), I18nService.Instance.Translate("清空库存记录"),
                MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            await AccountRecordsInteractionGate.Instance.ExecuteManualAsync(() => _store.ClearAsync(account.Id));
            if (AccountId == account.Id) await SelectAccountAsync(account.Id);
        }
        catch (Exception ex) { await ThemedMessageBox.ShowAsync(AccountRecordsErrorMessages.Describe(ex), I18nService.Instance.Translate("清空库存记录失败"), MessageBoxButton.OK); }
    }

    /// <summary>确认后把各账号共用的设置、补充字典和提醒规则恢复为预设值，不改动任何账号的库存。</summary>
    [RelayCommand]
    private async Task ResetToDefaults()
    {
        if (await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("将库存设置、补充字典和提醒规则恢复为预设值？\n这些内容由所有账号共用，原文件保存为 .bak 备份。各账号的库存不受影响；保留数量变小时，会清理超出上限的旧记录。"),
                I18nService.Instance.Translate("恢复预设值"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            await AccountRecordsInteractionGate.Instance.ExecuteManualAsync(() => _store.ResetToDefaultsAsync());
            ResetColumnWidths();
            await LoadPreferencesAsync();
            await SelectAccountAsync(AccountId);
        }
        catch (Exception ex) { await ThemedMessageBox.ShowAsync(AccountRecordsErrorMessages.Describe(ex), I18nService.Instance.Translate("恢复预设值失败"), MessageBoxButton.OK, ThemedMessageBox.MessageBoxIcon.Error); }
    }
}
