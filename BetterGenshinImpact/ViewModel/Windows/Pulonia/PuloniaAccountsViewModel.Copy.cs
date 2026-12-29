using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// “管理账号”窗口中的“从其他账号复制设置”：用另一个账号的内容覆盖所选账号，覆盖前自动备份。
/// 复制立即生效，不属于草稿。
/// </summary>
public partial class PuloniaAccountsViewModel
{
    /// <summary>复制选项是否展开。</summary>
    [ObservableProperty] private bool _isCopyOpen;

    /// <summary>可以作为来源的账号：除所选账号外的已保存账号。</summary>
    [ObservableProperty] private IReadOnlyList<PuloniaAccountItemViewModel> _copySources = [];

    /// <summary>来源账号。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private PuloniaAccountItemViewModel? _copySource;

    /// <summary>是否复制全部设置。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private bool _isCopyingSettings = true;

    /// <summary>是否复制战斗队伍；队伍取决于账号有哪些角色，默认不复制。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private bool _isCopyingCombatTeams;

    /// <summary>能否复制到所选账号：它已经保存，并且还有其他已保存的账号。</summary>
    private bool CanOpenCopy() => CanEdit && SelectedAccount is { Saved: not null } target
                                  && Accounts.Any(item => item.Saved is not null && !ReferenceEquals(item, target));

    /// <summary>展开复制选项，恢复默认选择；来源默认为当前账号，所选账号就是当前账号时为第一个其他账号。</summary>
    [RelayCommand(CanExecute = nameof(CanOpenCopy))]
    private void OpenCopy()
    {
        CopySources = Accounts.Where(item => item.Saved is not null && !ReferenceEquals(item, SelectedAccount)).ToArray();
        CopySource = CopySources.FirstOrDefault(item => item.Id == _accounts.CurrentAccountId) ?? CopySources.FirstOrDefault();
        IsCopyingSettings = true;
        IsCopyingCombatTeams = false;
        IsCopyOpen = true;
    }

    /// <summary>收起复制选项。</summary>
    [RelayCommand]
    private void CancelCopy() => IsCopyOpen = false;

    /// <summary>选择了来源和至少一项内容时可以复制。</summary>
    private bool CanCopy() => CopySource is not null && (IsCopyingSettings || IsCopyingCombatTeams);

    /// <summary>用来源账号的内容覆盖所选账号。</summary>
    [RelayCommand(CanExecute = nameof(CanCopy))]
    private async Task CopyAsync()
    {
        if (CopySource is not { } source || SelectedAccount is not { } target || IsBusy)
            return;
        IsCopyOpen = false;
        IsBusy = true;
        try
        {
            await _accounts.CopyAccountAsync(source.Id, target.Id, IsCopyingSettings, IsCopyingCombatTeams);
            var content = (IsCopyingSettings, IsCopyingCombatTeams) switch
            {
                (true, true) => "设置和战斗队伍",
                (true, false) => "设置",
                _ => "战斗队伍"
            };
            Message = $"已把“{source.Name}”的{content}复制到“{target.Name}”，原来的内容已备份。";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Message = "未复制：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
