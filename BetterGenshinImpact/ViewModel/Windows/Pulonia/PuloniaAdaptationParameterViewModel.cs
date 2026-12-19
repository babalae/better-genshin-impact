using System;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>高级设置中一项“适配这台电脑”的参数：没有单独设置时显示并使用全局配置。</summary>
public sealed partial class PuloniaAdaptationParameterViewModel : ObservableObject
{
    /// <summary>点击“恢复”后由高级设置移除本任务的单独设置。</summary>
    private readonly Action<PuloniaAdaptationParameterViewModel> _restore;

    /// <summary>参数的编辑字段，与任务设置使用同一种卡片。</summary>
    public PuloniaOneDragonParameterFieldViewModel Field { get; }

    /// <summary>本任务是否单独设置了这一项。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private bool _isOverridden;

    /// <summary>建立参数项。</summary>
    /// <param name="name">参数键。</param>
    /// <param name="schema">已补充中文说明的字段 Schema。</param>
    /// <param name="value">当前显示的值。</param>
    /// <param name="isOverridden">本任务是否单独设置了这一项。</param>
    /// <param name="edited">输入变化后的提交。</param>
    /// <param name="restore">恢复使用全局配置。</param>
    public PuloniaAdaptationParameterViewModel(string name, JObject schema, JToken? value, bool isOverridden,
        Action<PuloniaAdaptationParameterViewModel> edited, Action<PuloniaAdaptationParameterViewModel> restore)
    {
        _isOverridden = isOverridden;
        _restore = restore;
        Field = new PuloniaOneDragonParameterFieldViewModel(name, schema, value);
        Field.PropertyChanged += (_, _) => edited(this);
    }

    /// <summary>移除单独设置，恢复使用全局配置。</summary>
    [RelayCommand(CanExecute = nameof(IsOverridden))]
    private void Restore() => _restore(this);
}
