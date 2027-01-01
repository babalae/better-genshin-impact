using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Windows;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>注册对外接口所需的服务。</summary>
public static class ExternalAccessServiceCollectionExtensions
{
    /// <summary>
    /// 注册操作和对外接口。操作类和它们依赖的服务只在首次使用时创建；主程序和后台进程都执行操作，只有主程序提供接口。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="context">当前进程的角色。</param>
    public static void AddExternalAccess(this IServiceCollection services, InstanceContext context)
    {
        services.AddSingleton<ExternalAccessState>();
        services.AddSingleton(provider => new ExternalAccessTokenService(provider.GetRequiredService<IConfigService>().Get().ExternalAccessConfig));
        services.AddSingleton<ExternalEventHub>();
        services.AddSingleton<ExternalEventPublisher>();
        services.AddSingleton<ExternalDataChanges>();
        services.AddSingleton<ExternalDataChangeWatcher>();
        services.AddSingleton<ActivityReader>();
        services.AddSingleton<AccountReader>();
        services.AddSingleton<ExternalAccountFinder>();
        services.AddSingleton<RunReader>();
        services.AddSingleton<SoloRunHistory>();
        services.AddSingleton<ScriptFinder>();
        services.AddSingleton<TaskParameterDescriber>();
        services.AddSingleton<ExternalLogWebSocketHandler>();

        // 新增操作类时不需要在这里登记
        var operationTypes = typeof(IExternalOperations).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IExternalOperations)));
        foreach (var type in operationTypes)
        {
            services.AddSingleton(type);
            services.AddSingleton(provider => (IExternalOperations)provider.GetRequiredService(type));
        }
        services.AddSingleton(provider => new ExternalOperationRegistry(provider.GetServices<IExternalOperations>(),
            provider.GetRequiredService<ILogger<ExternalOperationRegistry>>()));
        // 部分服务的构造函数依赖界面线程
        services.AddSingleton(provider => new Lazy<ExternalOperationRegistry>(() =>
            Application.Current.Dispatcher.Invoke(provider.GetRequiredService<ExternalOperationRegistry>)));
        // 接口的入口；后台进程只执行主程序转来的操作，不使用
        services.AddSingleton<IAccountOperationHost>(provider => provider.GetRequiredService<AccountGameService>());
        services.AddSingleton(provider => new ExternalOperationDispatcher(provider.GetRequiredService<ExternalOperationRegistry>(),
            provider.GetRequiredService<IAccountOperationHost>(), provider.GetRequiredService<ExternalAccountFinder>(),
            provider.GetRequiredService<ILogger<ExternalOperationDispatcher>>()));
        if (context.IsRoot)
        {
            services.AddHostedService<ExternalAccessHost>();
        }
    }
}
