using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Http;
using BetterGenshinImpact.Service.ExternalAccess.Logging;
using BetterGenshinImpact.Service.Interface;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 在主程序中托管仅监听 loopback 的 HTTP、MCP 和实时日志 WebSocket 服务；后台进程不提供接口。
/// 开关和端口修改后立即生效。
/// </summary>
public sealed class ExternalAccessHost(
    IConfigService configService,
    ExternalAccessState state,
    ExternalAccessTokenService tokenService,
    ExternalLogForwarder logForwarder,
    IServiceProvider serviceProvider,
    ILogger<ExternalAccessHost> logger) : IHostedLifecycleService
{
    /// <summary>停止监听时等待未完成请求的时间，超过后直接断开，避免切换开关后长时间没有反应。</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>外部访问的开关和端口。</summary>
    private readonly ExternalAccessConfig _config = configService.Get().ExternalAccessConfig;

    /// <summary>保证启动和停止依次执行；连续切换开关时，排在后面的直接使用最新设置。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 实际承载外部协议端点的子 WebApplication。
    /// </summary>
    private WebApplication? _webApplication;

    /// <summary>正在运行的服务使用的接入方式和设置端口；没有运行时为 null。</summary>
    private (ExternalAccessFeatures Features, int Port)? _applied;

    /// <summary>事件发布和日志汇总是否已经开始。</summary>
    private bool _isBackgroundStarted;

    /// <summary>软件退出时取消切换和后台工作。</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>
    /// 按当前设置启动服务，此后设置变化时立即切换。在其他服务全部启动后执行，接口可用时软件已经能响应操作。
    /// </summary>
    /// <param name="cancellationToken">应用启动取消令牌。</param>
    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        _config.PropertyChanged += OnConfigChanged;
        await ApplyConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 停止并释放外部访问子 WebApplication。
    /// </summary>
    /// <param name="cancellationToken">应用停止取消令牌。</param>
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        _config.PropertyChanged -= OnConfigChanged;
        await _lifetime.CancelAsync().ConfigureAwait(false);

        // 正在进行的切换会因取消而很快结束
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_webApplication is not null)
            {
                await StopServerAsync(cancellationToken).ConfigureAwait(false);
                state.Update(ExternalAccessServiceStatus.Stopped, "外部访问服务已停止", "未启动");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>开关或端口变化后立即切换，不阻塞修改设置的界面线程。</summary>
    private void OnConfigChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ExternalAccessConfig.HttpApiEnabled) or nameof(ExternalAccessConfig.WebSocketEnabled)
            or nameof(ExternalAccessConfig.McpEnabled) or nameof(ExternalAccessConfig.Port))
        {
            ExternalDispatch.RunInBackground(logger, "切换外部访问服务", () => ApplyConfigAsync(_lifetime.Token));
        }
    }

    /// <summary>
    /// 让服务与当前设置一致：全部关闭时停止监听，否则按新的开关和端口重新监听。
    /// 各接入方式共用一个监听端口，因此切换其中一个时，其他接入方式的连接会短暂断开。
    /// </summary>
    private async Task ApplyConfigAsync(CancellationToken ct)
    {
        // 前一次切换总会在有限时间内结束，排队时不需要取消
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var features = new ExternalAccessFeatures(_config.HttpApiEnabled, _config.WebSocketEnabled, _config.McpEnabled);
            var target = (features, _config.Port);
            if (_applied == target)
            {
                return;
            }

            // 1. 停止原来的服务
            if (features.IsAnyEnabled)
            {
                state.Update(ExternalAccessServiceStatus.Starting, "正在启动本机外部访问服务", "未启动");
            }

            await StopServerAsync(ct).ConfigureAwait(false);
            if (!features.IsAnyEnabled)
            {
                state.Update(ExternalAccessServiceStatus.Disabled, "外部访问服务未启用", "未启动");
                return;
            }

            // 2. 令牌生成和持久化也属于服务启动流程，失败时只更新状态而不终止 WPF 主程序
            tokenService.EnsureToken();
            await ListenAsync(target.Port, features, ct).ConfigureAwait(false);
            _applied = target;

            // 3. 公布地址
            var address = $"http://127.0.0.1:{target.Port}";
            state.Update(ExternalAccessServiceStatus.Running, $"已启用 {features}", address);
            logger.LogInformation("外部访问服务已启动：{Address}，HTTP={HttpEnabled}，WebSocket={WebSocketEnabled}，MCP={McpEnabled}",
                address, features.Http, features.LogSocket, features.Mcp);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            state.Update(ExternalAccessServiceStatus.Failed, exception.Message, "未启动");
            logger.LogError(exception, "外部访问服务启动失败");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 软件正在退出
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>停止监听并断开全部连接；没有运行时不做任何事。</summary>
    private async Task StopServerAsync(CancellationToken ct)
    {
        _applied = null;
        if (_webApplication is not { } app)
        {
            return;
        }

        _webApplication = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StopTimeout);
        try
        {
            await app.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // 等待超时或主程序正在强制结束，继续释放子宿主
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }

        logger.LogInformation("外部访问服务已停止监听");
    }

    /// <summary>在设置中的端口开始监听。</summary>
    private async Task ListenAsync(int port, ExternalAccessFeatures features, CancellationToken ct)
    {
        if (port is < 1024 or > 65535)
        {
            throw new InvalidOperationException("端口必须在 1024 到 65535 之间。");
        }

        // 部分服务的构造函数依赖界面线程，统一在界面线程取得
        var operations = await ExternalDispatch.OnUiAsync(serviceProvider.GetRequiredService<ExternalOperationDispatcher>).ConfigureAwait(false);
        var server = new ExternalWebServer(features, tokenService, operations,
            serviceProvider.GetRequiredService<ExternalEventHub>(), serviceProvider.GetRequiredService<ExternalLogWebSocketHandler>());
        _webApplication = await server.StartAsync(port, ct).ConfigureAwait(false);
        StartBackgroundWork();
    }

    /// <summary>
    /// 开始发布事件和汇总日志。首次监听成功后才开始，从未启用时没有后台工作；
    /// 之后关闭服务也不停止，没有订阅方时事件直接丢弃，重新启用时不会重复监听。
    /// </summary>
    private void StartBackgroundWork()
    {
        if (_isBackgroundStarted)
        {
            return;
        }

        _isBackgroundStarted = true;
        serviceProvider.GetRequiredService<ExternalEventPublisher>().Start(_lifetime.Token);
        serviceProvider.GetRequiredService<ExternalDataChangeWatcher>().Start(_lifetime.Token);
        logForwarder.Receive();
    }
}
