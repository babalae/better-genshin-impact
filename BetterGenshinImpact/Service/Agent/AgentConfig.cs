using BetterGenshinImpact.Core.Llm;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>AI 助手的设置。密钥保存在 Windows 凭据管理器，不写在这里，见 <see cref="AgentConnectionService"/>。</summary>
[Serializable]
public partial class AgentConfig : ObservableObject
{
    /// <summary>服务商，取自 <see cref="LlmProvider"/>。</summary>
    [ObservableProperty]
    private string _provider = LlmProvider.OpenAiCompatible;

    /// <summary>服务地址；Anthropic 可以为空，表示官方地址。</summary>
    [ObservableProperty]
    private string _endpoint = string.Empty;

    /// <summary>模型名称；为空表示还没有连接模型。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    private string _model = string.Empty;

    /// <summary>模型能否调用工具；不能时只能聊天。</summary>
    [ObservableProperty]
    private bool _supportsTools = true;

    /// <summary>模型能否看图；不能时不提供截图。以连接测试的结果为准，没有测试过视为不能。</summary>
    [ObservableProperty]
    private bool _supportsImages;

    /// <summary>查看类操作的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _viewApproval = AgentApprovalMode.Direct;

    /// <summary>查看游戏画面的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _screenApproval = AgentApprovalMode.OncePerConversation;

    /// <summary>操作键鼠的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _inputApproval = AgentApprovalMode.OncePerConversation;

    /// <summary>启动和停止类操作的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _controlApproval = AgentApprovalMode.OncePerConversation;

    /// <summary>修改类操作的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _changeApproval = AgentApprovalMode.Always;

    /// <summary>是否已经连接过模型。</summary>
    [JsonIgnore]
    public bool IsConnected => Model.Length > 0;
}
