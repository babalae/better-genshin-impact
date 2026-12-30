using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Controls.Markdown;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>模式菜单中的一项。</summary>
/// <param name="mode">模式。</param>
/// <param name="name">名称。</param>
/// <param name="description">说明哪些操作会先问用户。</param>
public sealed partial class AgentModeOption(AgentPermissionMode mode, string name, string description) : ObservableObject
{
    /// <summary>模式。</summary>
    public AgentPermissionMode Mode { get; } = mode;

    /// <summary>名称。</summary>
    public string Name { get; } = name;

    /// <summary>说明哪些操作会先问用户。</summary>
    public string Description { get; } = description;

    /// <summary>是否为当前模式。</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>AI 助手的对话区：消息、确认卡片和输入框。</summary>
public sealed partial class AgentChatViewModel : ObservableObject
{
    /// <summary>切换到完全放行前的说明。</summary>
    private static string UnrestrictedWarning => I18nService.Instance.Translate("之后所有操作都不再询问，包括正在等你确认的，以及删除计划、清理空间、关闭游戏和退出软件，执行后可能无法恢复。\n\n助手读到的日志、脚本说明和游戏画面中，可能有诱导它做其他事情的内容。\n\n只对当前对话有效，新开或重新打开对话后恢复为平时的模式。");

    /// <summary>对话服务，消息直接绑定它的当前对话。</summary>
    public AgentService Service { get; }

    /// <summary>助手设置，用来提示模型不能调用工具。</summary>
    public AgentConfig Settings { get; }

    /// <summary>输入框中的文字。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _input = string.Empty;

    /// <summary>对话是否还没有内容；此时显示示例。</summary>
    [ObservableProperty]
    private bool _isEmpty = true;

    /// <summary>可以选择的模式。</summary>
    public IReadOnlyList<AgentModeOption> Modes { get; } =
    [
        new(AgentPermissionMode.Confirm, I18nService.Instance.Translate("逐项确认"), I18nService.Instance.Translate("看画面、操作键鼠、启动任务每个对话问一次，修改每次都问")),
        new(AgentPermissionMode.Auto, I18nService.Instance.Translate("自动"), I18nService.Instance.Translate("直接执行；删除、退出和不能撤销的修改先问你")),
        new(AgentPermissionMode.Unrestricted, I18nService.Instance.Translate("完全放行"), I18nService.Instance.Translate("全部直接执行，包括删除和退出；只对当前对话有效"))
    ];

    /// <summary>当前模式。</summary>
    public AgentModeOption CurrentMode => Modes.First(option => option.IsSelected);

    /// <summary>正在监听的对话内容。</summary>
    private INotifyCollectionChanged? _items;

    /// <summary>建立对话区。</summary>
    public AgentChatViewModel(AgentService service, AllConfig config)
    {
        Service = service;
        Settings = config.AgentConfig;
        service.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AgentService.Conversation))
            {
                WatchConversation();
            }
            else if (args.PropertyName == nameof(AgentService.IsBusy))
            {
                SendCommand.NotifyCanExecuteChanged();
            }
            else if (args.PropertyName == nameof(AgentService.Mode))
            {
                UpdateMode();
            }
        };
        WatchConversation();
        UpdateMode();
    }

    /// <summary>发送输入框中的内容。</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync()
    {
        var text = Input;
        Input = string.Empty;
        return Service.SendAsync(text);
    }

    /// <summary>有内容并且没有在回复时才能发送。</summary>
    private bool CanSend() => !Service.IsBusy && !string.IsNullOrWhiteSpace(Input);

    /// <summary>停止当前回复。</summary>
    [RelayCommand]
    private void Stop() => Service.Stop();

    /// <summary>把示例填进输入框，不直接发送。</summary>
    [RelayCommand]
    private void UseExample(string text) => Input = text;

    /// <summary>允许一个操作。</summary>
    [RelayCommand]
    private Task AllowAsync(AgentApproval approval) => Service.DecideAsync(approval, true);

    /// <summary>不允许一个操作。</summary>
    [RelayCommand]
    private Task RejectAsync(AgentApproval approval) => Service.DecideAsync(approval, false);

    /// <summary>
    /// 切换模式；切换到完全放行前先说明后果。
    /// 切换后可能接着回复，等到回复结束命令才算完成，所以要允许同时执行，否则这段时间不能再次切换。
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SetModeAsync(AgentPermissionMode mode)
    {
        if (mode == AgentPermissionMode.Unrestricted && Service.Mode != mode)
        {
            var result = await ThemedMessageBox.WarningAsync(UnrestrictedWarning,
                I18nService.Instance.Translate("完全放行"), MessageBoxButton.OKCancel, MessageBoxResult.Cancel);
            if (result != MessageBoxResult.OK)
            {
                return;
            }
        }

        await Service.SetModeAsync(mode);
    }

    /// <summary>撤销一次修改。</summary>
    [RelayCommand]
    private Task UndoAsync(AgentApproval approval) => Service.UndoAsync(approval);

    /// <summary>从中断的地方继续。</summary>
    [RelayCommand]
    private Task RetryAsync() => Service.RetryAsync();

    /// <summary>在浏览器中打开回复里的网页；链接由模型写出，其他类型的地址不打开。</summary>
    [RelayCommand]
    private void OpenLink(MarkdownLinkRequest request)
    {
        if (request.Target is { IsAbsoluteUri: true } target && (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps))
        {
            Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true });
        }
    }

    /// <summary>更新菜单中选中的模式。</summary>
    private void UpdateMode()
    {
        foreach (var option in Modes)
        {
            option.IsSelected = option.Mode == Service.Mode;
        }

        OnPropertyChanged(nameof(CurrentMode));
    }

    /// <summary>换成另一个对话时重新监听它的内容。</summary>
    private void WatchConversation()
    {
        if (_items is not null)
        {
            _items.CollectionChanged -= OnItemsChanged;
        }

        _items = Service.Conversation.Items;
        _items.CollectionChanged += OnItemsChanged;
        IsEmpty = Service.Conversation.Items.Count == 0;
    }

    /// <summary>更新是否还没有内容。</summary>
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => IsEmpty = Service.Conversation.Items.Count == 0;
}
