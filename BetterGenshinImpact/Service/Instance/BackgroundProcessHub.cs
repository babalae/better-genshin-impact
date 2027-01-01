using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Monitor;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.Instance.MessageHandlers;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Instance;

/// <summary>
/// 主程序端的进程间通信：接受后台进程的连接，转发消息。只负责通信，不判断账号和游戏状态，
/// 见 Docs/design/account-first.md 第 3 节。后台进程中不启动。
/// </summary>
public sealed class BackgroundProcessHub : IHostedService, IAsyncDisposable, IInstanceConnectionOwner
{
    /// <summary>
    /// 等待后台进程响应的上限；执行操作不受它限制。
    /// </summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 启动阶段取得的首个命名管道和进程信息。
    /// </summary>
    private readonly InstanceBootstrap _bootstrap;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger<BackgroundProcessHub> _logger;

    /// <summary>
    /// 汇总全部进程的日志。
    /// </summary>
    private readonly LogHub _logHub;

    /// <summary>
    /// 桌面分身的相对鼠标转发。
    /// </summary>
    private readonly RelativeMouseMessageHandler _relativeMouse;

    /// <summary>
    /// 已经说明身份的后台进程连接，键为进程标识。
    /// </summary>
    private readonly ConcurrentDictionary<int, InstanceConnection> _connections = new();

    /// <summary>
    /// 停止监听并断开全部连接。
    /// </summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>
    /// 主窗口就绪前收到的命令行。
    /// </summary>
    private readonly Queue<string[]> _pendingActivations = new();

    /// <summary>
    /// 主窗口是否已经能处理命令行；与 <see cref="_pendingActivations"/> 一起由后者的锁保护。
    /// </summary>
    private bool _isActivationReady;

    /// <summary>
    /// 监听循环。
    /// </summary>
    private Task? _acceptLoop;

    /// <summary>
    /// 创建主程序端通信。
    /// </summary>
    /// <param name="bootstrap">启动阶段取得的命名管道</param>
    /// <param name="serviceProvider">相对鼠标使用时才取得桌面分身服务，避免互相依赖</param>
    /// <param name="rawInputMonitor">相对鼠标采集</param>
    /// <param name="configService">读取桌面分身的鼠标模式</param>
    /// <param name="logHub">汇总全部进程的日志</param>
    /// <param name="logger">日志</param>
    public BackgroundProcessHub(InstanceBootstrap bootstrap, IServiceProvider serviceProvider, RawInputMonitor rawInputMonitor,
        IConfigService configService, LogHub logHub, ILogger<BackgroundProcessHub> logger)
    {
        _bootstrap = bootstrap;
        _logHub = logHub;
        _logger = logger;
        _relativeMouse = new RelativeMouseMessageHandler(Context, serviceProvider, rawInputMonitor, _ => false, logger);
        if (Context.IsRoot)
        {
            _relativeMouse.SetGameMouseModeEnabled(configService.Get().ChildSessionConfig.GameMouseModeEnabled);
        }
    }

    /// <summary>
    /// 后台进程已连接并说明身份。以下事件都在通信线程上触发。
    /// </summary>
    public event Action<InstanceEndpoint>? Connected;

    /// <summary>
    /// 后台进程的连接已断开；进程不一定已经退出。
    /// </summary>
    public event Action<InstanceEndpoint>? Disconnected;

    /// <summary>
    /// 后台进程上报了新的游戏状态。
    /// </summary>
    public event Action<InstanceEndpoint, GameReport>? StateReceived;

    /// <summary>
    /// 桌面分身里按快捷键切换了一项设置，参数为快捷键设置的属性名和切换后的值。
    /// </summary>
    public event Action<InstanceEndpoint, string, bool>? HotkeyReceived;

    /// <summary>
    /// 用户再次双击程序，或在命令行再次启动；参数为完整的命令行。
    /// </summary>
    public event Action<string[]>? ActivationRequested;

    /// <summary>
    /// 当前进程的角色。
    /// </summary>
    private InstanceContext Context => _bootstrap.Context;

    /// <summary>
    /// 桌面分身是否使用游戏鼠标模式。
    /// </summary>
    public bool IsGameMouseModeEnabled => _relativeMouse.IsGameMouseModeEnabled;

    /// <summary>
    /// 切换桌面分身的鼠标模式。
    /// </summary>
    /// <param name="enabled">是否使用游戏鼠标模式</param>
    public void SetGameMouseModeEnabled(bool enabled) => _relativeMouse.SetGameMouseModeEnabled(enabled);

    /// <summary>
    /// 已连接的全部后台进程。
    /// </summary>
    public IReadOnlyList<InstanceEndpoint> GetConnected()
        => _connections.Values.Select(connection => connection.RemoteEndpoint).OfType<InstanceEndpoint>().ToArray();

    /// <summary>
    /// 主窗口已经能处理命令行：依次处理之前收到的。
    /// </summary>
    public void MarkActivationReady()
    {
        string[][] pending;
        lock (_pendingActivations)
        {
            _isActivationReady = true;
            pending = [.. _pendingActivations];
            _pendingActivations.Clear();
        }

        foreach (var arguments in pending)
        {
            ActivationRequested?.Invoke(arguments);
        }
    }

    /// <summary>
    /// 在后台进程中执行一个操作并等待结果，不限制时间；连接断开时抛出 <see cref="IOException"/>。
    /// </summary>
    /// <param name="endpoint">后台进程</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="arguments">参数对象的 JSON 文本</param>
    /// <param name="ct">取消等待；已经开始的操作不会因此停止</param>
    /// <exception cref="InstanceRequestException">操作失败</exception>
    internal async Task<InvokeResponse> InvokeAsync(InstanceEndpoint endpoint, string operation, string arguments, CancellationToken ct)
        => (await SendAsync(endpoint, InstanceOperations.Invoke, new InvokeRequest { Operation = operation, Arguments = arguments },
            Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false)).Read<InvokeResponse>();

    /// <summary>
    /// 显示或收起后台进程的游戏画面窗口。
    /// </summary>
    /// <param name="endpoint">后台进程</param>
    /// <param name="isVisible">是否显示</param>
    public Task SetWindowVisibleAsync(InstanceEndpoint endpoint, bool isVisible)
        => SendAsync(endpoint, InstanceOperations.Window, new WindowRequest { IsVisible = isVisible }, RequestTimeout, _lifetime.Token);

    /// <summary>
    /// 通知全部后台进程重新读取设置；没有连上的在重新连接时会自己读取。
    /// </summary>
    public async Task NotifySettingsChangedAsync()
    {
        foreach (var endpoint in GetConnected())
        {
            try
            {
                await SendAsync(endpoint, InstanceOperations.SettingsChanged, null, RequestTimeout, _lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
            {
                _logger.LogDebug(exception, "通知后台进程 {ProcessId} 重新读取设置失败", endpoint.ProcessId);
            }
        }
    }

    /// <summary>
    /// 请求后台进程结束；对方接受后返回，不等待退出。
    /// </summary>
    /// <param name="endpoint">后台进程</param>
    public Task ExitAsync(InstanceEndpoint endpoint)
        => SendAsync(endpoint, InstanceOperations.Exit, null, RequestTimeout, _lifetime.Token);

    /// <summary>
    /// 向一个后台进程发送请求并检查响应。
    /// </summary>
    private async Task<InstanceIpcEnvelope> SendAsync(InstanceEndpoint endpoint, string operation, object? data, TimeSpan timeout,
        CancellationToken ct)
    {
        if (!_connections.TryGetValue(endpoint.ProcessId, out var connection))
        {
            throw new InvalidOperationException("操作这个游戏的后台进程没有连接。");
        }

        var response = await connection.SendRequestAsync(operation, data, timeout, ct).ConfigureAwait(false);
        InstanceRequestException.ThrowIfFailed(response);
        return response;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Context.IsRoot)
        {
            var firstServer = _bootstrap.TakeFirstServer() ?? throw new InvalidOperationException("主程序未取得首个命名管道服务端。");
            _acceptLoop = AcceptLoopAsync(firstServer, _lifetime.Token);
            _logger.LogDebug("开始等待后台进程连接：{PipeName}", Context.RootPipeName);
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
        _relativeMouse.Stop();
        foreach (var connection in _connections.Values.ToArray())
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        if (_acceptLoop is { } loop)
        {
            await loop.ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _bootstrap.Dispose();
    }

    /// <summary>
    /// 持续接受新连接，直到停止。
    /// </summary>
    private async Task AcceptLoopAsync(NamedPipeServerStream firstServer, CancellationToken ct)
    {
        NamedPipeServerStream? server = firstServer;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                server ??= InstancePipeFactory.CreateServer(Context.RootPipeName, firstPipeInstance: false);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connection = new InstanceConnection(server, this, _logger);
                server = null;
                connection.Start(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 软件退出
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "命名管道监听异常终止，后台进程无法再连接");
        }
        finally
        {
            server?.Dispose();
        }
    }

    /// <inheritdoc />
    Task<InstanceIpcEnvelope> IInstanceConnectionOwner.HandleRequestAsync(InstanceConnection connection, InstanceIpcEnvelope request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Task.FromResult(Handle(connection, request));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "处理后台进程的消息失败：{Operation}", request.Operation);
            return Task.FromResult(InstanceIpcEnvelope.Failure(request, "invalid_request", exception.GetBaseException().Message));
        }
    }

    /// <summary>
    /// 按消息类型处理；除第一条 <c>hello</c> 外都要求对方已说明身份。
    /// </summary>
    private InstanceIpcEnvelope Handle(InstanceConnection connection, InstanceIpcEnvelope request)
    {
        if (request.Operation == InstanceOperations.Hello)
        {
            return InstanceIpcEnvelope.Response(request, AcceptHello(connection, request.Read<HelloRequest>()));
        }

        var endpoint = connection.RemoteEndpoint ?? throw new InvalidOperationException("连接还没有说明身份。");
        switch (request.Operation)
        {
            case InstanceOperations.State:
                StateReceived?.Invoke(endpoint, request.Read<GameReport>());
                break;
            case InstanceOperations.Hotkey:
                var hotkey = request.Read<HotkeyRequest>();
                HotkeyReceived?.Invoke(endpoint, hotkey.Name, hotkey.IsEnabled);
                break;
            case InstanceOperations.Log:
                foreach (var entry in request.Read<InstanceLogBatch>().Entries)
                {
                    _logHub.Publish(entry, endpoint.AccountId);
                }

                break;
            case InstanceOperations.RelativeMouseSubscribe:
                return _relativeMouse.HandleSubscribe(connection, request);
            case InstanceOperations.RelativeMouseUnsubscribe:
                return _relativeMouse.HandleUnsubscribe(connection, request);
            default:
                throw new InvalidOperationException($"不支持的消息：{request.Operation}");
        }

        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 登记后台进程；再次双击程序时转交命令行。进程和会话以命名管道提供的为准，不使用对方声称的值。
    /// </summary>
    private HelloResponse AcceptHello(InstanceConnection connection, HelloRequest hello)
    {
        if (connection.RemoteEndpoint is not null)
        {
            throw new InvalidOperationException("连接已经说明过身份。");
        }

        if (hello.InstanceType == BetterGiInstanceType.Primary)
        {
            Activate(hello.Arguments);
            return new HelloResponse { IsAccepted = false, RootProcessId = Context.ProcessId, RootSessionId = Context.WindowsSessionId };
        }

        if (connection.ClientProcessId is not { } processId || connection.ClientSessionId is not { } sessionId)
        {
            throw new InvalidOperationException("无法取得后台进程的进程标识或会话。");
        }

        if (string.IsNullOrEmpty(hello.AccountId))
        {
            throw new InvalidOperationException("后台进程没有说明所属的账号。");
        }

        if ((hello.InstanceType == BetterGiInstanceType.ChildSession) == (sessionId == Context.WindowsSessionId))
        {
            throw new InvalidOperationException("后台进程所在的 Windows 会话与它的类型不符。");
        }

        var endpoint = new InstanceEndpoint
        {
            InstanceType = hello.InstanceType,
            ProcessId = processId,
            WindowsSessionId = sessionId,
            StartedAt = GetStartTime(processId),
            AccountId = hello.AccountId
        };
        connection.RemoteEndpoint = endpoint;
        _connections[processId] = connection;
        _logger.LogInformation("后台进程已连接：{Type}，进程 {ProcessId}，会话 {SessionId}", endpoint.InstanceType, processId, sessionId);
        Connected?.Invoke(endpoint);
        return new HelloResponse { IsAccepted = true, RootProcessId = Context.ProcessId, RootSessionId = Context.WindowsSessionId };
    }

    /// <summary>
    /// 转交命令行；主窗口还没有就绪时先保留。
    /// </summary>
    private void Activate(string[] arguments)
    {
        lock (_pendingActivations)
        {
            if (!_isActivationReady)
            {
                _pendingActivations.Enqueue(arguments);
                return;
            }
        }

        ActivationRequested?.Invoke(arguments);
    }

    /// <inheritdoc />
    void IInstanceConnectionOwner.OnExitAccepted()
    {
        // 主程序不接受退出请求
    }

    /// <inheritdoc />
    bool IInstanceConnectionOwner.ReceiveRelativeMouseBatch(InstanceConnection connection, ulong firstSequence,
        IReadOnlyList<RelativeMouseSample> samples) => false;

    /// <inheritdoc />
    void IInstanceConnectionOwner.ReceiveRelativeMouseResult(InstanceConnection connection, RelativeMouseResult result)
        => _relativeMouse.HandleResult(connection, result);

    /// <inheritdoc />
    void IInstanceConnectionOwner.ConnectionClosed(InstanceConnection connection)
    {
        if (connection.RemoteEndpoint is { } endpoint
            && _connections.TryRemove(new KeyValuePair<int, InstanceConnection>(endpoint.ProcessId, connection)))
        {
            if (endpoint.InstanceType == BetterGiInstanceType.ChildSession)
            {
                _relativeMouse.RemoveTarget(endpoint.WindowsSessionId);
            }

            _logger.LogInformation("后台进程的连接已断开：{Type}，进程 {ProcessId}", endpoint.InstanceType, endpoint.ProcessId);
            try
            {
                Disconnected?.Invoke(endpoint);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "处理后台进程断开失败");
            }
        }

        _ = connection.DisposeAsync().AsTask();
    }

    /// <summary>
    /// 进程的启动时间；读取失败不影响登记，使用当前时间。
    /// </summary>
    private static DateTimeOffset GetStartTime(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return DateTimeOffset.UtcNow;
        }
    }
}
