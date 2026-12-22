using System;
using BetterGenshinImpact.Pulonia.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>“完成后”中的一个操作选项，以单选按钮显示。</summary>
public sealed partial class PuloniaCompletionActionOptionViewModel : ObservableObject
{
    /// <summary>用户选中本项时通知所属的“完成后”设置。</summary>
    private readonly Action<PuloniaCompletionAction> _selected;

    /// <summary>对应的操作。</summary>
    public PuloniaCompletionAction Action { get; }

    /// <summary>显示名称。</summary>
    public string Name { get; }

    /// <summary>是否选中；取消选中由选择其他项引起，不单独处理。</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>建立选项。</summary>
    /// <param name="action">对应的操作。</param>
    /// <param name="name">显示名称。</param>
    /// <param name="selected">选中时的回调。</param>
    public PuloniaCompletionActionOptionViewModel(PuloniaCompletionAction action, string name, Action<PuloniaCompletionAction> selected)
    {
        Action = action;
        Name = name;
        _selected = selected;
    }

    /// <summary>选中后写入计划。</summary>
    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
            _selected(Action);
    }
}
