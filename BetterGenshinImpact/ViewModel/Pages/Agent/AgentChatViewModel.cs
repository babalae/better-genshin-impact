using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.View.Controls.Markdown;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>AI 助手的对话区：消息、确认卡片和输入框。</summary>
public sealed partial class AgentChatViewModel : ObservableObject
{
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
        };
        WatchConversation();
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

    /// <summary>撤销一次设置修改。</summary>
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
