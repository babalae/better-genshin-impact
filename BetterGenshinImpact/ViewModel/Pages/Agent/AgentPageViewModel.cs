using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>AI 助手页当前显示的部分。</summary>
public enum AgentPageSection
{
    /// <summary>对话。</summary>
    Chat,

    /// <summary>连接模型。</summary>
    Connection,

    /// <summary>助手设置。</summary>
    Settings
}

/// <summary>确认方式的一个选项。</summary>
/// <param name="Mode">确认方式。</param>
/// <param name="Name">名称。</param>
public sealed record AgentApprovalOption(AgentApprovalMode Mode, string Name);

/// <summary>AI 助手页：在对话、连接模型和设置之间切换，打开历史对话。</summary>
public sealed partial class AgentPageViewModel : ViewModel
{
    /// <summary>对话服务。</summary>
    private readonly AgentService _service;

    /// <summary>对话区。</summary>
    public AgentChatViewModel Chat { get; }

    /// <summary>连接模型的表单。</summary>
    public AgentConnectionViewModel Connection { get; }

    /// <summary>助手设置。</summary>
    public AgentConfig Settings { get; }

    /// <summary>自动模式下，每类操作可以选择的确认方式。</summary>
    public IReadOnlyList<AgentApprovalOption> ApprovalOptions { get; } =
        CreateOptions(AgentApprovalMode.Direct, AgentApprovalMode.OncePerConversation, AgentApprovalMode.Always);

    /// <summary>当前显示的部分。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(CanReturn))]
    private AgentPageSection _section;

    /// <summary>是否显示历史对话。</summary>
    [ObservableProperty]
    private bool _isHistoryOpen;

    /// <summary>历史对话，每次打开时重新读取。</summary>
    [ObservableProperty]
    private IReadOnlyList<AgentConversationSummary> _history = [];

    /// <summary>页面标题。</summary>
    public string Title => Section switch
    {
        AgentPageSection.Connection => I18nService.Instance.Translate("连接模型"),
        AgentPageSection.Settings => I18nService.Instance.Translate("助手设置"),
        _ => _service.Conversation.Title is { Length: > 0 } title ? title : I18nService.Instance.Translate("新对话")
    };

    /// <summary>能否返回对话；第一次使用时要先连接模型。</summary>
    public bool CanReturn => Section != AgentPageSection.Chat && Settings.IsConnected;

    /// <summary>已连接的服务和模型能否看图。</summary>
    public string ServiceDescription => string.Join(I18nService.Instance.Translate("，"),
        new[] { ServiceName, Settings.SupportsImages ? I18nService.Instance.Translate("能看图") : I18nService.Instance.Translate("不能看图，或连接时没有测试过") }.Where(text => text.Length > 0));

    /// <summary>已连接的服务，显示域名。</summary>
    private string ServiceName => Uri.TryCreate(Settings.Endpoint, UriKind.Absolute, out var uri) ? uri.Host
        : Settings.Provider == LlmProvider.Anthropic ? "Anthropic" : string.Empty;

    /// <summary>建立页面。</summary>
    public AgentPageViewModel(AgentService service, AgentChatViewModel chat, AgentConnectionViewModel connection, AllConfig config)
    {
        _service = service;
        Chat = chat;
        Connection = connection;
        Settings = config.AgentConfig;
        connection.Saved += (_, _) =>
        {
            OnPropertyChanged(nameof(ServiceDescription));
            ReturnToChat();
        };
        // 标题在发送第一句话时确定，换对话时也会改变
        service.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Title));
        if (!Settings.IsConnected)
        {
            ShowConnection();
        }
    }

    /// <summary>新开对话。</summary>
    [RelayCommand]
    private void StartNew()
    {
        _service.StartNew();
        ReturnToChat();
    }

    /// <summary>显示连接模型的表单。</summary>
    [RelayCommand]
    private void ShowConnection()
    {
        Connection.Load();
        Section = AgentPageSection.Connection;
    }

    /// <summary>显示设置。</summary>
    [RelayCommand]
    private void ShowSettings()
    {
        IsHistoryOpen = false;
        Section = AgentPageSection.Settings;
    }

    /// <summary>打开或收起历史对话。</summary>
    [RelayCommand]
    private async Task ToggleHistoryAsync()
    {
        if (!IsHistoryOpen)
        {
            History = await _service.ListAsync();
        }

        IsHistoryOpen = !IsHistoryOpen;
    }

    /// <summary>返回对话。</summary>
    [RelayCommand]
    private void ReturnToChat()
    {
        Connection.Close();
        IsHistoryOpen = false;
        Section = AgentPageSection.Chat;
    }

    /// <summary>打开历史对话。</summary>
    [RelayCommand]
    private async Task OpenConversationAsync(AgentConversationSummary summary)
    {
        if (await _service.OpenAsync(summary.Id))
        {
            ReturnToChat();
            return;
        }

        ThemedMessageBox.Warning(_service.IsBusy ? I18nService.Instance.Translate("正在回复，请先停止再打开其他对话。") : I18nService.Instance.Translate("这个对话已损坏，不能打开。"));
    }

    /// <summary>删除历史对话。</summary>
    [RelayCommand]
    private async Task DeleteConversationAsync(AgentConversationSummary summary)
    {
        var result = await ThemedMessageBox.QuestionAsync(string.Format(I18nService.Instance.Translate("删除对话“{0}”？删除后无法找回。"), summary.Title),
            I18nService.Instance.Translate("删除对话"), MessageBoxButton.OKCancel);
        if (result == MessageBoxResult.OK)
        {
            _service.Delete(summary.Id);
            History = await _service.ListAsync();
        }
    }

    /// <summary>建立确认方式的选项。</summary>
    private static AgentApprovalOption[] CreateOptions(params AgentApprovalMode[] modes) => Array.ConvertAll(modes, mode => new AgentApprovalOption(mode,
        mode switch
        {
            AgentApprovalMode.Direct => I18nService.Instance.Translate("直接执行"),
            AgentApprovalMode.OncePerConversation => I18nService.Instance.Translate("每个对话问一次"),
            _ => I18nService.Instance.Translate("每次都问")
        }));
}
