using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.ExternalAccess.Logging;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Linq;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>注册对外接口所需的服务。</summary>
public static class ExternalAccessServiceCollectionExtensions
{
    /// <summary>注册对外接口；操作类和它们依赖的服务只在启用对外接口后才创建。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="context">当前实例上下文。</param>
    public static void AddExternalAccess(this IServiceCollection services, InstanceContext context)
    {
        var identity = ExternalInstanceIdentity.From(context);
        services.AddSingleton(identity);
        services.AddSingleton<ExternalAccessState>();
        services.AddSingleton(_ => new ExternalAccessTokenService());
        services.AddSingleton(_ => new ExternalEventHub(identity.Id));
        services.AddSingleton<ExternalEventPublisher>();
        services.AddSingleton<ExternalDataChanges>();
        services.AddSingleton<ExternalDataChangeWatcher>();
        services.AddSingleton<ExternalLogForwarder>();
        services.AddSingleton<ActivityReader>();
        services.AddSingleton<RunReader>();
        services.AddSingleton<SoloRunHistory>();
        services.AddSingleton<ScriptFinder>();
        services.AddSingleton<TaskParameterDescriber>();
        services.AddSingleton<ExternalInstanceManager>();
        services.AddSingleton<ExternalLogWebSocketHandler>();

        // 新增操作类时不需要在这里登记
        var operationTypes = typeof(IExternalOperations).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IExternalOperations)));
        foreach (var type in operationTypes)
        {
            services.AddSingleton(typeof(IExternalOperations), type);
        }

        services.AddSingleton(provider => new ExternalOperationRegistry(provider.GetServices<IExternalOperations>(),
            context.IsRoot, provider.GetRequiredService<ILogger<ExternalOperationRegistry>>()));
        services.AddHostedService<ExternalAccessHost>();
    }
}
