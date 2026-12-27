using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 计划的“完成后”设置，新一条龙页与任务计划页共用：完成后操作、检查每日奖励和通知。
/// 修改走文档的自动保存与撤销。
/// </summary>
public sealed partial class PuloniaPlanCompletionViewModel : ObservableObject
{
    /// <summary>当前计划文档。</summary>
    private PuloniaTaskPlanDocumentViewModel? _document;

    /// <summary>当前计划的设置；没有选择计划时为默认值。</summary>
    private PuloniaPlanCompletion Current => _document?.Completion ?? new PuloniaPlanCompletion();

    /// <summary>完成后操作的选项，可以同时勾选多项。</summary>
    public IReadOnlyList<PuloniaCompletionActionOptionViewModel> Actions { get; }

    /// <summary>弹出层是否展开，只在任务计划页使用。</summary>
    [ObservableProperty] private bool _isOpen;

    /// <summary>是否检查每日奖励并通知。</summary>
    public bool CheckRewards
    {
        get => Current.CheckRewards;
        set => Update(Current with { CheckRewards = value });
    }

    /// <summary>是否在开始和结束时发送通知。</summary>
    public bool Notify
    {
        get => Current.Notify;
        set => Update(Current with { Notify = value });
    }

    /// <summary>一行摘要，例如“检查每日奖励、发送通知、关机”；没有设置时为“不做其他操作”。</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Current.CheckRewards) parts.Add(Text("检查每日奖励"));
            if (Current.Notify) parts.Add(Text("发送通知"));
            parts.AddRange(Actions.Where(option => Current.Action.HasFlag(option.Action)).Select(option => option.Name));
            return parts.Count == 0 ? Text("不做其他操作") : string.Join("、", parts);
        }
    }

    /// <summary>所选操作的影响说明，每项一行；不需要说明时为空。</summary>
    public string ActionHint
    {
        get
        {
            var hints = new List<string>();
            if (Current.Action.HasFlag(PuloniaCompletionAction.CloseChildSession))
                hints.Add(Text("桌面分身中的程序会一起关闭；还在运行任务时，会等它结束。"));
            if (Current.Action.HasFlag(PuloniaCompletionAction.Shutdown))
                hints.Add(Text("60 秒后关机，需要取消时按 Win + R，运行 shutdown /a。其他实例还在运行时，会等它们结束。"));
            if (Current.Action.HasFlag(PuloniaCompletionAction.CloseApp))
                hints.Add(Text("BetterGI 关闭后，之后的定时任务不会运行。"));
            return string.Join(Environment.NewLine, hints);
        }
    }

    /// <summary>是否显示影响说明。</summary>
    public bool HasActionHint => ActionHint.Length > 0;

    /// <summary>建立“完成后”设置。</summary>
    public PuloniaPlanCompletionViewModel() => Actions =
    [
        CreateOption(PuloniaCompletionAction.CloseGame, "关闭游戏"),
        CreateOption(PuloniaCompletionAction.CloseChildSession, "关闭桌面分身"),
        CreateOption(PuloniaCompletionAction.Shutdown, "关机"),
        CreateOption(PuloniaCompletionAction.CloseApp, "关闭 BetterGI")
    ];

    /// <summary>切换到另一份计划，并随它的内容刷新。</summary>
    /// <param name="document">当前计划；没有选择时为 null。</param>
    public void SetDocument(PuloniaTaskPlanDocumentViewModel? document)
    {
        if (_document is { } old)
        {
            old.ContentChanged -= OnDocumentChanged;
            old.PropertyChanged -= OnDocumentPropertyChanged;
        }
        _document = document;
        IsOpen = false;
        if (document is not null)
        {
            document.ContentChanged += OnDocumentChanged;
            document.PropertyChanged += OnDocumentPropertyChanged;
        }
        Refresh();
    }

    /// <summary>展开弹出层。</summary>
    [RelayCommand]
    private void Open() => IsOpen = true;

    /// <summary>计划内容变化（含撤销）后刷新。</summary>
    private void OnDocumentChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>从磁盘重新载入会重建任务树，此时设置也可能变化。</summary>
    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PuloniaTaskPlanDocumentViewModel.RootNode))
            Refresh();
    }

    /// <summary>建立一个操作选项，勾选变化后写入计划，不影响其他选项。</summary>
    private PuloniaCompletionActionOptionViewModel CreateOption(PuloniaCompletionAction action, string name)
        => new(action, Text(name), (value, isSelected) => Update(Current with
        {
            Action = isSelected ? Current.Action | value : Current.Action & ~value
        }));

    /// <summary>写入计划；值没有变化时文档不产生撤销记录。</summary>
    private void Update(PuloniaPlanCompletion completion)
    {
        if (_document is { } document)
            document.Completion = completion;
    }

    /// <summary>按计划当前的设置刷新勾选项和文字；与计划一致的勾选不会再次写入计划。</summary>
    private void Refresh()
    {
        foreach (var option in Actions)
            option.IsSelected = Current.Action.HasFlag(option.Action);
        OnPropertyChanged(nameof(CheckRewards));
        OnPropertyChanged(nameof(Notify));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(ActionHint));
        OnPropertyChanged(nameof(HasActionHint));
    }

    /// <summary>取界面语言的文字。</summary>
    private static string Text(string key) => I18nService.Instance.Translate(key);
}
