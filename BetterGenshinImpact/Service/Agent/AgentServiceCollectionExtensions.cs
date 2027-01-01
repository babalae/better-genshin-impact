using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Logging;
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
        // 其他接入方式省略账号时使用第一个账号，助手使用窗口当前的账号
        services.AddSingleton<Func<ExternalOperationDispatcher>>(provider => () => provider.GetRequiredService<ExternalOperationDispatcher>()
            .WithDefaultAccount(() => provider.GetRequiredService<IAccountConfigService>().CurrentAccountId));
        services.AddSingleton<Func<LlmConnection, IChatClient>>(_ => connection => connection.CreateClient());
        services.AddSingleton<AgentPrivacyFilter>();
        services.AddSingleton<AgentApprovalDescriber>();
        services.AddSingleton<AgentChangeUndo>();
        services.AddSingleton<AgentImageStore>();
        services.AddSingleton(provider => new AgentConversationStore(AgentConversationStore.DefaultDirectory,
            provider.GetRequiredService<ILogger<AgentConversationStore>>()));
        services.AddSingleton(provider => new AgentToolbox(provider.GetRequiredService<Func<ExternalOperationDispatcher>>(),
            provider.GetRequiredService<AgentPrivacyFilter>(), provider.GetRequiredService<AgentImageStore>(), Global.Absolute("log"),
            provider.GetRequiredService<IAgentNavigator>, provider.GetRequiredService<ILogger<ExternalOperationRegistry>>()));
        services.AddSingleton(provider => new AgentGameLog(provider.GetRequiredService<LogHub>(),
            accountId => provider.GetRequiredService<AccountGameService>().Find(accountId) is { Place: GamePlace.Local },
            provider.GetRequiredService<ILogger<AgentGameLog>>()));
        services.AddSingleton<AgentRunTracker>();
        services.AddSingleton<AgentService>();
        services.AddSingleton<IStorageAreaProvider>(provider => new AgentStorageAreaProvider(provider.GetRequiredService<AgentService>));
    }
}
