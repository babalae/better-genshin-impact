using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Monitor;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.Instance.MessageHandlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Instance;

/// <summary>
/// 后台进程端的进程间通信：连接主程序，断开后每秒重试，直到主程序回来或本进程退出。主程序中不启动。
/// </summary>
public sealed class RootProcessClient : IHostedService, IAsyncDisposable, IInstanceConnectionOwner
{
    /// <summary>
    /// 等待主程序响应的上限。
    /// </summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 重新连接的间隔。
    /// </summary>
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 当前进程的角色和管道名。
    /// </summary>
    private readonly InstanceBootstrap _bootstrap;

    /// <summary>
    /// 收到请求时才取得处理者，避免与它互相依赖。
    /// </summary>
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger<RootProcessClient> _logger;

    /// <summary>
    /// 桌面分身里执行主程序转发的相对鼠标。
    /// </summary>
    private readonly RelativeMouseMessageHandler _relativeMouse;

    /// <summary>
    /// 停止重试并断开。
    /// </summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>
    /// 主程序已接受的连接；没有连接时为 null。
    /// </summary>
    private volatile InstanceConnection? _connection;

    /// <summary>
    /// 连接循环。
    /// </summary>
    private Task? _connectLoop;

    /// <summary>
    /// 创建后台进程端通信。
    /// </summary>
    public RootProcessClient(InstanceBootstrap bootstrap, IServiceProvider serviceProvider, RawInputMonitor rawInputMonitor,
        ILogger<RootProcessClient> logger)
    {
        _bootstrap = bootstrap;
        _serviceProvider = serviceProvider;
        _logger = logger;
        _relativeMouse = new RelativeMouseMessageHandler(Context, serviceProvider, rawInputMonitor,
            connection => ReferenceEquals(connection, _connection), logger);
    }

    /// <summary>
    /// 主程序已接受连接，包括重新连接。在通信线程上触发。
    /// </summary>
    public event Action? Connected;

    /// <summary>
    /// 当前是否连接着主程序。
    /// </summary>
    public bool IsConnected => _connection is not null;

    /// <summary>
    /// 当前进程的角色。
    /// </summary>
    private InstanceContext Context => _bootstrap.Context;

    /// <inheritdoc />
    bool IInstanceConnectionOwner.IsGameMouseModeEnabled => false;

    /// <summary>
    /// 上报游戏状态。
    /// </summary>
    /// <param name="report">游戏状态</param>
    /// <exception cref="InvalidOperationException">没有连接主程序</exception>
    public Task ReportAsync(GameReport report) => SendAsync(InstanceOperations.State, report);

    /// <summary>
    /// 把桌面分身里按下的快捷键交给主程序处理。
    /// </summary>
    /// <param name="name">快捷键设置的属性名</param>
    /// <exception cref="InvalidOperationException">没有连接主程序</exception>
    public Task SendHotkeyAsync(string name, bool isEnabled)
        => SendAsync(InstanceOperations.Hotkey, new HotkeyRequest { Name = name, IsEnabled = isEnabled });

    /// <summary>
    /// 转发一批日志。
    /// </summary>
    /// <param name="batch">日志</param>
    /// <exception cref="InvalidOperationException">没有连接主程序</exception>
    public Task ForwardLogsAsync(InstanceLogBatch batch) => SendAsync(InstanceOperations.Log, batch);

    /// <summary>
    /// 向主程序发送消息并检查响应。
    /// </summary>
    private async Task SendAsync(string operation, object data)
    {
        var connection = _connection ?? throw new InvalidOperationException("没有连接 BetterGI 主程序。");
        InstanceRequestException.ThrowIfFailed(
            await connection.SendRequestAsync(operation, data, RequestTimeout, _lifetime.Token).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Context.IsRoot)
        {
            _connectLoop = ConnectLoopAsync(_lifetime.Token);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_lifetime.IsCancellationRequested)
        {
            return;
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_connectLoop is { } loop)
        {
            await loop.ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    /// <summary>
    /// 保持与主程序的连接。断开不影响正在执行的任务；没有主程序时由后台游戏宿主决定何时退出。
    /// </summary>
    private async Task ConnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            InstanceConnection? connection = null;
            try
            {
                var client = new NamedPipeClientStream(".", Context.RootPipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.WriteThrough);
                try
                {
                    await client.ConnectAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                connection = new InstanceConnection(client, this, _logger);
                connection.Start(ct);
                await SayHelloAsync(connection, ct).ConfigureAwait(false);
                await connection.Completion.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException
                                                  or OperationCanceledException or ObjectDisposedException)
            {
                if (!ct.IsCancellationRequested)
                {
                    _logger.LogDebug(exception, "连接 BetterGI 主程序失败，稍后重试");
                }
            }
            catch (Exception exception)
            {
                // 主程序拒绝了本进程，重试不会有不同的结果
                _logger.LogError(exception, "BetterGI 主程序拒绝了连接，本进程退出");
                await _serviceProvider.GetRequiredService<IBackgroundRequestHandler>().ExitAsync().ConfigureAwait(false);
                return;
            }
            finally
            {
                _connection = null;
                if (connection is not null)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
            }

            try
            {
                await Task.Delay(ReconnectDelay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 说明身份，主程序接受后开始使用这条连接。
    /// </summary>
    private async Task SayHelloAsync(InstanceConnection connection, CancellationToken ct)
    {
        var response = await connection.SendRequestAsync(InstanceOperations.Hello,
            new HelloRequest { InstanceType = Context.InstanceType, AccountId = Context.AccountId }, RequestTimeout, ct).ConfigureAwait(false);
        InstanceRequestException.ThrowIfFailed(response);
        var hello = response.Read<HelloResponse>();
        Context.SetRootSessionId(hello.RootSessionId);
        connection.RemoteEndpoint = new InstanceEndpoint
        {
            InstanceType = BetterGiInstanceType.Primary,
            ProcessId = hello.RootProcessId,
            WindowsSessionId = hello.RootSessionId,
            StartedAt = DateTimeOffset.UtcNow
        };
        _connection = connection;
        _logger.LogInformation("已连接 BetterGI 主程序：进程 {ProcessId}", hello.RootProcessId);
        Connected?.Invoke();
        if (Context.InstanceType == BetterGiInstanceType.ChildSession)
        {
            InstanceRequestException.ThrowIfFailed(await connection.SendRequestAsync(InstanceOperations.RelativeMouseSubscribe, null,
                RequestTimeout, ct).ConfigureAwait(false));
        }
    }

    /// <inheritdoc />
    async Task<InstanceIpcEnvelope> IInstanceConnectionOwner.HandleRequestAsync(InstanceConnection connection, InstanceIpcEnvelope request,
        CancellationToken cancellationToken)
    {
        try
        {
            var handler = _serviceProvider.GetRequiredService<IBackgroundRequestHandler>();
            switch (request.Operation)
            {
                case InstanceOperations.Invoke:
                    return InstanceIpcEnvelope.Response(request,
                        await handler.InvokeAsync(request.Read<InvokeRequest>(), cancellationToken).ConfigureAwait(false));
                case InstanceOperations.Window:
                    await handler.SetWindowVisibleAsync(request.Read<WindowRequest>().IsVisible).ConfigureAwait(false);
                    break;
                case InstanceOperations.SettingsChanged:
                    handler.OnSettingsChanged();
                    break;
                case InstanceOperations.Exit:
                    // 写回响应后由连接结束本进程
                    break;
                default:
                    throw new InvalidOperationException($"不支持的消息：{request.Operation}");
            }

            return InstanceIpcEnvelope.Response(request);
        }
        catch (ExternalAccessException exception)
        {
            return InstanceIpcEnvelope.Failure(request, exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "处理主程序的消息失败：{Operation}", request.Operation);
            return InstanceIpcEnvelope.Failure(request, ExternalErrorCodes.OperationFailed, exception.GetBaseException().Message);
        }
    }

    /// <inheritdoc />
    void IInstanceConnectionOwner.OnExitAccepted()
        => ExternalDispatch.RunInBackground(_logger, "退出后台进程", _serviceProvider.GetRequiredService<IBackgroundRequestHandler>().ExitAsync);

    /// <inheritdoc />
    bool IInstanceConnectionOwner.ReceiveRelativeMouseBatch(InstanceConnection connection, ulong firstSequence,
        IReadOnlyList<RelativeMouseSample> samples) => _relativeMouse.HandleBatch(connection, firstSequence, samples);

    /// <inheritdoc />
    void IInstanceConnectionOwner.ReceiveRelativeMouseResult(InstanceConnection connection, RelativeMouseResult result)
    {
        // 只有主程序会收到执行结果
    }

    /// <inheritdoc />
    void IInstanceConnectionOwner.ConnectionClosed(InstanceConnection connection)
    {
        if (ReferenceEquals(_connection, connection))
        {
            _connection = null;
        }
    }

    /// <summary>
    /// 立即正常退出本进程。网页版云原神还开着时要先退出它，见 <see cref="IBackgroundRequestHandler.ExitAsync"/>。
    /// </summary>
    internal static void ShutdownApplication()
    {
        if (Application.Current is { } application)
        {
            _ = application.Dispatcher.BeginInvoke(new Action(application.Shutdown));
        }
        else
        {
            Environment.Exit(0);
        }
    }
}
