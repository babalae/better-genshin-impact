using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>注册 AI 助手所需的服务。</summary>
public static class AgentServiceCollectionExtensions
{
    /// <summary>注册 AI 助手；操作类和它们依赖的服务只在第一次对话时创建。</summary>
    public static void AddAgent(this IServiceCollection services)
    {
        services.AddSingleton<Func<ExternalOperationRegistry>>(provider => provider.GetRequiredService<ExternalOperationRegistry>);
        services.AddSingleton<Func<LlmConnection, IChatClient>>(_ => connection => connection.CreateClient());
        services.AddSingleton<AgentConnectionService>();
        services.AddSingleton<AgentPrivacyFilter>();
        services.AddSingleton<AgentApprovalDescriber>();
        services.AddSingleton<AgentChangeUndo>();
        services.AddSingleton<AgentImageStore>();
        services.AddSingleton(provider => new AgentConversationStore(AgentConversationStore.DefaultDirectory,
            provider.GetRequiredService<ILogger<AgentConversationStore>>()));
        services.AddSingleton(provider => new AgentToolbox(provider.GetRequiredService<Func<ExternalOperationRegistry>>(),
            provider.GetRequiredService<AgentPrivacyFilter>(), provider.GetRequiredService<AgentImageStore>(), Global.Absolute("log"),
            provider.GetRequiredService<ILogger<ExternalOperationRegistry>>()));
        services.AddSingleton<AgentService>();
    }
}
