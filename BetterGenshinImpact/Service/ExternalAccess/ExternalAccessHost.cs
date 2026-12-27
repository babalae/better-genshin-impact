using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Http;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.ExternalAccess.Logging;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 在每个 BetterGI 实例内托管仅监听 loopback 的 HTTP 与 MCP 服务，主实例另外提供实时日志 WebSocket。
/// </summary>
public sealed class ExternalAccessHost(
    IConfigService configService,
    InstanceService instanceService,
    ExternalInstanceIdentity identity,
    ExternalAccessState state,
    ExternalAccessTokenService tokenService,
    ExternalLogForwarder logForwarder,
    IServiceProvider serviceProvider,
    ILogger<ExternalAccessHost> logger) : IHostedLifecycleService
{
    /// <summary>子实例自动分配端口时最多尝试的个数。</summary>
    private const int ChildPortAttempts = 20;

    /// <summary>
    /// 实际承载外部协议端点的子 WebApplication。
    /// </summary>
    private WebApplication? _webApplication;

    /// <summary>停止实例状态检查。</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>子实例需要上报给主实例的接口状态，重新连接主实例后再次上报。</summary>
    private ExternalAccessReport? _report;

    /// <summary>
    /// 按启动时配置创建并启动 loopback 子 WebApplication。在其他服务全部启动后执行，接口可用时软件已经能响应操作。
    /// </summary>
    /// <param name="cancellationToken">应用启动取消令牌。</param>
    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        var config = configService.Get().ExternalAccessConfig;
        var isPrimary = identity.PathPrefix.Length == 0;
        // 网页依赖 HTTP API
        var features = new ExternalAccessFeatures(config.HttpApiEnabled, config.WebSocketEnabled && isPrimary, config.McpEnabled,
            config.HttpApiEnabled && isPrimary ? Path.Combine(AppContext.BaseDirectory, ExternalWebUi.DirectoryName) : null);
        if (!features.IsAnyEnabled)
        {
            state.Update(ExternalAccessServiceStatus.Disabled, "外部访问服务未启用", "未启动");
            ReportToPrimary(null, "没有启用外部访问服务。");
            return;
        }

        state.Update(ExternalAccessServiceStatus.Starting, "正在启动本机外部访问服务", "未启动");
        try
        {
            // 令牌生成和持久化也属于服务启动流程，失败时只更新状态而不终止 WPF 主程序。
            tokenService.EnsureToken();
            var port = await ListenAsync(config.Port, features, cancellationToken).ConfigureAwait(false);
            var address = $"http://127.0.0.1:{port}{identity.PathPrefix}";
            state.BaseUrl = features.Http ? identity.GetBaseUrl(port) : null;
            state.WebUiAddress = features.WebUiDirectory is null ? null : $"{address}/";
            state.Update(ExternalAccessServiceStatus.Running, "配置开关和端口将在下次重启时重新加载", address);
            logger.LogInformation("外部访问服务已启动：{Address}，HTTP={HttpEnabled}，WebSocket={WebSocketEnabled}，MCP={McpEnabled}",
                address, features.Http, features.LogSocket, features.Mcp);
            ReportToPrimary(features.Http ? port : null, features.Http ? null : "没有启用 HTTP API。");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            state.Update(ExternalAccessServiceStatus.Failed, exception.Message, "未启动");
            logger.LogError(exception, "外部访问服务启动失败");
            ReportToPrimary(null, $"外部访问服务启动失败：{exception.Message}");
        }
    }

    /// <summary>
    /// 停止并释放外部访问子 WebApplication。
    /// </summary>
    /// <param name="cancellationToken">应用停止取消令牌。</param>
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_webApplication is not { } app)
        {
            return;
        }

        _webApplication = null;
        try
        {
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 主程序正在强制结束，继续释放子宿主。
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }

        state.Update(ExternalAccessServiceStatus.Stopped, "外部访问服务已停止", "未启动");
    }

    /// <inheritdoc />
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>主实例使用设置中的端口；子实例从下一个端口开始，使用第一个可用的端口。</summary>
    /// <returns>实际监听的端口。</returns>
    private async Task<int> ListenAsync(int configuredPort, ExternalAccessFeatures features, CancellationToken ct)
    {
        if (configuredPort is < 1024 or > 65535)
        {
            throw new InvalidOperationException("端口必须在 1024 到 65535 之间。");
        }

        // 部分服务的构造函数依赖界面线程，统一在界面线程取得
        var operations = await ExternalDispatch.OnUiAsync(serviceProvider.GetRequiredService<ExternalOperationRegistry>).ConfigureAwait(false);
        var server = new ExternalWebServer(features, identity, tokenService, operations,
            serviceProvider.GetRequiredService<ExternalEventHub>(), serviceProvider.GetRequiredService<ExternalLogWebSocketHandler>());
        var isPrimary = identity.PathPrefix.Length == 0;
        var ports = isPrimary ? [configuredPort] : Enumerable.Range(configuredPort + 1, ChildPortAttempts).Where(port => port <= 65535).ToArray();
        (_webApplication, var usedPort) = await server.StartAsync(ports, ct).ConfigureAwait(false);

        // 开始监听后再发布事件和检查子实例，启动失败时不留下后台工作
        serviceProvider.GetRequiredService<ExternalEventPublisher>().Start(_lifetime.Token);
        serviceProvider.GetRequiredService<ExternalDataChangeWatcher>().Start(_lifetime.Token);
        if (isPrimary)
        {
            _ = serviceProvider.GetRequiredService<ExternalInstanceManager>().WatchAsync(_lifetime.Token);
            logForwarder.Receive();
        }
        else
        {
            _ = logForwarder.ForwardAsync(_lifetime.Token);
        }

        return usedPort;
    }

    /// <summary>子实例向主实例上报接口状态，此后每次重新连接主实例时再报一次。</summary>
    /// <param name="port">HTTP API 端口；不可用时为 null。</param>
    /// <param name="message">不可用的原因。</param>
    private void ReportToPrimary(int? port, string? message)
    {
        if (identity.PathPrefix.Length == 0)
        {
            return;
        }

        _report = new ExternalAccessReport { Port = port, Message = message };
        instanceService.RootConnected += SendReport;
        SendReport();
    }

    /// <summary>发送接口状态；没有连接主实例时忽略，连接后会再次发送。</summary>
    private void SendReport() => _ = Task.Run(async () =>
    {
        try
        {
            await instanceService.ReportExternalAccessAsync(_report!).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "向主实例上报对外接口状态失败，重新连接后再次上报");
        }
    });
}
