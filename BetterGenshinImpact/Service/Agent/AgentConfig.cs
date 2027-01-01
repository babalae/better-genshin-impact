using BetterGenshinImpact.Core.Llm;
using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>AI 助手的设置。供应商和模型在 <see cref="LlmConfig"/> 中统一管理。</summary>
[Serializable]
public partial class AgentConfig : ObservableObject
{
    /// <summary>选择的模型；没有选择时使用第一个，见 <see cref="LlmConfig.Find"/>。</summary>
    [ObservableProperty]
    private LlmModelReference? _selectedModel;

    /// <summary>对话使用的模式。完全放行只对一个对话有效，不保存在这里，见 <see cref="AgentService.Mode"/>。</summary>
    [ObservableProperty]
    private AgentPermissionMode _mode = AgentPermissionMode.Auto;

    /// <summary>自动模式下，查看游戏画面的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _autoScreenApproval = AgentApprovalMode.Direct;

    /// <summary>自动模式下，操作键鼠的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _autoInputApproval = AgentApprovalMode.Direct;

    /// <summary>自动模式下，启动和停止类操作的确认方式。</summary>
    [ObservableProperty]
    private AgentApprovalMode _autoControlApproval = AgentApprovalMode.Direct;

    /// <summary>自动模式下，修改类操作的确认方式；不能撤销的修改不受影响，始终要问。</summary>
    [ObservableProperty]
    private AgentApprovalMode _autoChangeApproval = AgentApprovalMode.Direct;
}
