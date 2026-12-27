using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using BetterGenshinImpact.GameTask.SoloTask.Execution;

namespace BetterGenshinImpact.Service.Instance.MessageHandlers;

/// <summary>
/// 负责分发和处理 JSON 格式的实例 IPC 请求。
/// 连接建立、重连与关闭仍由 <see cref="InstanceService"/> 编排，本类只处理消息语义。
/// </summary>
internal sealed class InstanceRequestHandler
{
    private static readonly TimeSpan ForwardRequestTimeout = TimeSpan.FromSeconds(5);

    private readonly InstanceContext _context;
    private readonly InstanceMessageState _state;
    private readonly RelativeMouseMessageHandler _relativeMouseMessageHandler;
    private readonly Action<string[]> _enqueueActivation;
    private readonly Action<WebViewMessage> _dispatchWebViewMessage;
    /// <summary>
    /// 当前进程的独立任务执行协调器。
    /// </summary>
    private readonly SoloTaskExecutionService _soloTaskExecutionService;
    /// <summary>
    /// 根实例接收子实例状态上报后的缓存更新入口。
    /// </summary>
    private readonly Action<InstanceConnection, SoloTaskStatusSnapshot> _receiveSoloTaskStatus;
    /// <summary>
    /// 子实例连接集合发生变化时通知上层服务刷新公开状态。
    /// </summary>
    private readonly Action _connectedInstancesChanged;
    /// <summary>
    /// pulonia.run.* 一步下发请求的处理器。
    /// </summary>
    private readonly PuloniaRunMessageHandler _puloniaRunMessageHandler;
    /// <summary>
    /// 根实例收到关闭桌面分身的请求时通知上层服务，只发出通知、不等待关闭完成。
    /// </summary>
    private readonly Action _childSessionCloseRequested;
    /// <summary>
    /// 根实例接收子实例对外接口状态后的缓存更新入口。
    /// </summary>
    private readonly Action<InstanceEndpoint, ExternalAccessReport> _receiveExternalAccessReport;
    /// <summary>
    /// 根实例接收子实例转发的日志。
    /// </summary>
    private readonly Action<InstanceEndpoint, InstanceLogBatch> _receiveLogs;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<Guid, InstanceIpcEnvelope> _activationResponses = new();

    internal InstanceRequestHandler(
        InstanceContext context,
        InstanceMessageState state,
        RelativeMouseMessageHandler relativeMouseMessageHandler,
        Action<string[]> enqueueActivation,
        Action<WebViewMessage> dispatchWebViewMessage,
        SoloTaskExecutionService soloTaskExecutionService,
        Action<InstanceConnection, SoloTaskStatusSnapshot> receiveSoloTaskStatus,
        Action connectedInstancesChanged,
        PuloniaRunMessageHandler puloniaRunMessageHandler,
        Action childSessionCloseRequested,
        Action<InstanceEndpoint, ExternalAccessReport> receiveExternalAccessReport,
        Action<InstanceEndpoint, InstanceLogBatch> receiveLogs,
        ILogger logger)
    {
        _receiveLogs = receiveLogs;
        _receiveExternalAccessReport = receiveExternalAccessReport;
        _childSessionCloseRequested = childSessionCloseRequested;
        _puloniaRunMessageHandler = puloniaRunMessageHandler;
        _context = context;
        _state = state;
        _relativeMouseMessageHandler = relativeMouseMessageHandler;
        _enqueueActivation = enqueueActivation;
        _dispatchWebViewMessage = dispatchWebViewMessage;
        _soloTaskExecutionService = soloTaskExecutionService;
        _receiveSoloTaskStatus = receiveSoloTaskStatus;
        _connectedInstancesChanged = connectedInstancesChanged;
        _logger = logger;
    }

    /// <summary>
    /// 将请求路由到对应处理方法，并把可预期的请求错误转换为失败响应。
    /// </summary>
    internal async Task<InstanceIpcEnvelope?> HandleAsync(
        InstanceConnection connection,
        InstanceIpcEnvelope request,
        CancellationToken cancellationToken)
    {
        try
        {
            return request.Operation switch
            {
                InstanceOperations.Ping => InstanceIpcEnvelope.Response(
                    request,
                    _context.ToEndpoint()),
                InstanceOperations.ConnectionOpen =>
                    await HandleConnectionOpenAsync(
                        connection,
                        request,
                        cancellationToken).ConfigureAwait(false),
                InstanceOperations.ActivationDispatch => HandleActivationDispatch(
                    connection,
                    request),
                InstanceOperations.ApplicationShutdown => HandleApplicationShutdown(
                    connection,
                    request),
                InstanceOperations.ChildSessionClose => HandleChildSessionClose(connection, request),
                InstanceOperations.RelativeMouseSubscribe =>
                    _relativeMouseMessageHandler.HandleSubscribe(connection, request),
                InstanceOperations.RelativeMouseUnsubscribe =>
                    _relativeMouseMessageHandler.HandleUnsubscribe(connection, request),
                InstanceOperations.WebViewList => HandleWebViewList(connection, request),
                InstanceOperations.WebViewSend =>
                    await HandleWebViewSendAsync(
                        connection,
                        request,
                        cancellationToken).ConfigureAwait(false),
                InstanceOperations.WebViewMessage => HandleWebViewMessage(connection, request),
                InstanceOperations.TaskStart => await HandleTaskStartAsync(
                    connection,
                    request).ConfigureAwait(false),
                InstanceOperations.TaskStop => await HandleTaskStopAsync(
                    connection,
                    request).ConfigureAwait(false),
                InstanceOperations.TaskStatusGet => HandleTaskStatusGet(connection, request),
                InstanceOperations.TaskStatusChanged => HandleTaskStatusChanged(connection, request),
                // 子实例处理 submit 时要固定快照、入队后才响应，期间本连接的接收循环等待；
                // 运行状态上报由后台发送，不依赖本次响应，不会互相等待。
                InstanceOperations.PuloniaRunSubmit =>
                    await _puloniaRunMessageHandler.HandleSubmitAsync(
                        connection.RemoteEndpoint,
                        request,
                        cancellationToken).ConfigureAwait(false),
                InstanceOperations.PuloniaRunCancel =>
                    await _puloniaRunMessageHandler.HandleCancelAsync(
                        connection.RemoteEndpoint,
                        request,
                        cancellationToken).ConfigureAwait(false),
                InstanceOperations.PuloniaRunChanged =>
                    _puloniaRunMessageHandler.HandleChanged(connection.RemoteEndpoint, request),
                InstanceOperations.ExternalAccessChanged => HandleExternalAccessChanged(connection, request),
                InstanceOperations.LogsForward => HandleLogsForward(connection, request),
                _ => InstanceIpcEnvelope.Failure(
                    request,
                    "unsupported_operation",
                    $"不支持的实例 IPC 操作：{request.Operation}")
            };

            // 多实例独立任务通过 task.* 操作启动、停止并回传状态；
            // 长时间运行的任务不会阻塞本次 IPC 请求，完成状态由后续状态消息同步。
        }
        catch (Exception exception) when (exception is ArgumentException
                                          or InvalidOperationException
                                          or IOException
                                          or TimeoutException
                                          or JsonException)
        {
            _logger.LogWarning(exception, "处理实例 IPC 请求失败：{Operation}", request.Operation);
            return InstanceIpcEnvelope.Failure(
                request,
                "invalid_request",
                exception.GetBaseException().Message);
        }
    }

    /// <summary>
    /// 激活消息按 RequestId 去重，避免管道重试导致主窗口被重复激活。
    /// </summary>
    private InstanceIpcEnvelope HandleActivationDispatch(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        if (_context.InstanceType == BetterGiInstanceType.Primary
            || connection.RemoteEndpoint?.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以向 BetterGI 客户端分发激活消息。");
        }

        if (_activationResponses.TryGetValue(request.RequestId, out var cachedResponse))
        {
            return cachedResponse;
        }

        var activation =
            request.Data?.ToObject<ActivationDispatchRequest>(InstanceIpcProtocol.Serializer)
            ?? throw new ArgumentException("激活请求缺少命令行参数。");
        _enqueueActivation(activation.Arguments);
        return CacheActivationResponse(
            request.RequestId,
            InstanceIpcEnvelope.Response(request));
    }

    /// <summary>
    /// 校验请求来自根实例后，安排当前子实例在响应写回后退出。
    /// </summary>
    private InstanceIpcEnvelope HandleApplicationShutdown(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        if (_context.InstanceType == BetterGiInstanceType.Primary
            || connection.RemoteEndpoint?.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以请求关闭 BetterGI 子实例。");
        }

        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 根实例接受已登记子实例的关闭桌面分身请求。请求方可能就在分身里，
    /// 要先响应再关闭，否则它等待响应期间无法正常退出。
    /// </summary>
    private InstanceIpcEnvelope HandleChildSessionClose(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        if (_context.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以关闭桌面分身。");
        }

        _ = RequireRegisteredEndpoint(connection);
        _childSessionCloseRequested();
        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 校验子实例身份和启动记录后，将当前连接登记为有效子连接。
    /// v2 不再校验父实例 ID 或启动记录，而是使用根管道客户端的真实 PID 和 Session。
    /// </summary>
    private async Task<InstanceIpcEnvelope> HandleConnectionOpenAsync(
        InstanceConnection connection,
        InstanceIpcEnvelope request,
        CancellationToken cancellationToken)
    {
        if (_context.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以接受客户端连接登记。");
        }
        if (connection.RemoteEndpoint is not null)
        {
            throw new InvalidOperationException("当前管道连接已经完成登记。");
        }
        if (connection.ClientProcessId is not { } processId
            || connection.ClientSessionId is not { } sessionId)
        {
            throw new InvalidOperationException("无法取得命名管道客户端的进程或 Session 信息。");
        }

        var open =
            request.Data?.ToObject<ConnectionOpenRequest>(InstanceIpcProtocol.Serializer)
            ?? throw new ArgumentException("连接登记请求缺少数据。");
        if (open.RequestedType == BetterGiInstanceType.WebView)
        {
            // 实例名只用于识别和展示，不在这里判重：同名互斥由实例名互斥体保证。
            // 应用内重启时旧连接可能还没被清理，在这里判重会误拒新进程
            var instanceName = WebViewInstanceStore.TryNormalizeName(open.InstanceName, out var normalizedName, out _)
                ? normalizedName
                : null;
            var endpoint = CreateEndpoint(
                BetterGiInstanceType.WebView,
                processId,
                sessionId,
                instanceName);
            connection.RemoteEndpoint = endpoint;
            RegisteredInstanceConnection? replaced = null;
            lock (_state.RegistrationLock)
            {
                if (_state.WebViewConnectionsByProcessId.TryGetValue(
                        processId,
                        out var existing)
                    && !ReferenceEquals(existing.Connection, connection))
                {
                    replaced = existing;
                }
                _state.WebViewConnectionsByProcessId[processId] =
                    new RegisteredInstanceConnection(endpoint, connection);
            }
            if (replaced is not null)
            {
                _ = replaced.Connection.DisposeAsync().AsTask();
            }

            _logger.LogInformation(
                "WebView 已连接根实例：名称 {InstanceName}，进程 {ProcessId}，Session {SessionId}",
                instanceName ?? "(无)",
                processId,
                sessionId);
            _connectedInstancesChanged();
            return CreateOpenResponse(
                request,
                ConnectionOpenDisposition.Accepted,
                BetterGiInstanceType.WebView);
        }

        if (open.RequestedType == BetterGiInstanceType.ChildSession
            && sessionId == _context.WindowsSessionId)
        {
            throw new InvalidOperationException(
                "ChildSession 不能与根实例位于相同 Windows Session。");
        }

        if (sessionId == _context.WindowsSessionId)
        {
            if (_activationResponses.TryGetValue(request.RequestId, out var cachedResponse))
            {
                return cachedResponse;
            }

            _enqueueActivation(open.Arguments);
            return CacheActivationResponse(
                request.RequestId,
                CreateOpenResponse(
                    request,
                    ConnectionOpenDisposition.ActivationForwarded,
                    BetterGiInstanceType.Primary));
        }

        RegisteredInstanceConnection? duplicate;
        RegisteredInstanceConnection? replacedConnection = null;
        var childEndpoint = CreateEndpoint(
            BetterGiInstanceType.ChildSession,
            processId,
            sessionId);
        lock (_state.RegistrationLock)
        {
            _state.BetterGiConnectionsBySession.TryGetValue(sessionId, out duplicate);
            var canReplace = duplicate is null
                             || duplicate.Endpoint.ProcessId == processId
                             || open.RestartFromProcessId == duplicate.Endpoint.ProcessId;
            if (canReplace)
            {
                if (duplicate is not null
                    && !ReferenceEquals(duplicate.Connection, connection))
                {
                    replacedConnection = duplicate;
                }
                connection.RemoteEndpoint = childEndpoint;
                _state.BetterGiConnectionsBySession[sessionId] =
                    new RegisteredInstanceConnection(childEndpoint, connection);
                duplicate = null;
            }
        }

        if (duplicate is not null)
        {
            if (_activationResponses.TryGetValue(request.RequestId, out var cachedResponse))
            {
                return cachedResponse;
            }

            try
            {
                var activationResponse = await duplicate.Connection.SendRequestAsync(
                    InstanceOperations.ActivationDispatch,
                    new ActivationDispatchRequest { Arguments = open.Arguments },
                    ForwardRequestTimeout,
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccessfulResponse(activationResponse);
                return CacheActivationResponse(
                    request.RequestId,
                    CreateOpenResponse(
                        request,
                        ConnectionOpenDisposition.ActivationForwarded,
                        BetterGiInstanceType.ChildSession));
            }
            catch (Exception exception) when (exception is IOException
                                              or TimeoutException
                                              or OperationCanceledException)
            {
                _logger.LogDebug(
                    exception,
                    "向 Session {SessionId} 的现有 BetterGI 转发激活失败，改为接纳新连接",
                    sessionId);
                lock (_state.RegistrationLock)
                {
                    if (_state.BetterGiConnectionsBySession.TryGetValue(
                            sessionId,
                            out var current)
                        && ReferenceEquals(current.Connection, duplicate.Connection))
                    {
                        connection.RemoteEndpoint = childEndpoint;
                        _state.BetterGiConnectionsBySession[sessionId] =
                            new RegisteredInstanceConnection(childEndpoint, connection);
                        replacedConnection = duplicate;
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Session {sessionId} 的 BetterGI 连接已发生变化。");
                    }
                }
            }
        }

        if (replacedConnection is not null)
        {
            _ = replacedConnection.Connection.DisposeAsync().AsTask();
        }

        _logger.LogInformation(
            "桌面分身 BetterGI 已连接根实例：进程 {ProcessId}，Session {SessionId}",
            processId,
            sessionId);
        _connectedInstancesChanged();
        return CreateOpenResponse(
            request,
            ConnectionOpenDisposition.Accepted,
            BetterGiInstanceType.ChildSession);
    }

    private InstanceIpcEnvelope HandleWebViewList(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        var requester = RequireRegisteredEndpoint(connection);
        if (requester.InstanceType == BetterGiInstanceType.WebView)
        {
            throw new InvalidOperationException("WebView 不能枚举其他 WebView。");
        }

        var endpoints = _state.WebViewConnectionsByProcessId.Values
            .Where(x => requester.InstanceType == BetterGiInstanceType.Primary
                        || x.Endpoint.WindowsSessionId == requester.WindowsSessionId)
            .Select(x => x.Endpoint)
            .OrderBy(x => x.InstanceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ProcessId)
            .ToArray();
        return InstanceIpcEnvelope.Response(
            request,
            new WebViewListResponse { Endpoints = endpoints });
    }

    private async Task<InstanceIpcEnvelope> HandleWebViewSendAsync(
        InstanceConnection connection,
        InstanceIpcEnvelope request,
        CancellationToken cancellationToken)
    {
        var requester = RequireRegisteredEndpoint(connection);
        if (requester.InstanceType == BetterGiInstanceType.WebView)
        {
            throw new InvalidOperationException("WebView 不能通过根实例向其他 WebView 转发消息。");
        }

        var send = request.Data?.ToObject<WebViewSendRequest>(InstanceIpcProtocol.Serializer)
                   ?? throw new ArgumentException("WebView 转发请求缺少数据。");
        if (string.IsNullOrWhiteSpace(send.Operation))
        {
            throw new ArgumentException("WebView 转发请求缺少操作名称。");
        }
        if (!_state.WebViewConnectionsByProcessId.TryGetValue(
                send.TargetProcessId,
                out var target))
        {
            throw new InvalidOperationException(
                $"WebView 进程 {send.TargetProcessId} 当前不在线。");
        }
        if (requester.InstanceType == BetterGiInstanceType.ChildSession
            && target.Endpoint.WindowsSessionId != requester.WindowsSessionId)
        {
            throw new InvalidOperationException("桌面分身不能访问其他 Session 中的 WebView。");
        }

        var targetResponse = await target.Connection.SendRequestAsync(
            InstanceOperations.WebViewMessage,
            new WebViewMessage
            {
                SourceProcessId = requester.ProcessId,
                Operation = send.Operation,
                Data = send.Data
            },
            ForwardRequestTimeout,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccessfulResponse(targetResponse);
        return InstanceIpcEnvelope.Response(request);
    }

    private InstanceIpcEnvelope HandleWebViewMessage(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        if (_context.InstanceType != BetterGiInstanceType.WebView
            || connection.RemoteEndpoint?.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以向 WebView 分发消息。");
        }

        var message = request.Data?.ToObject<WebViewMessage>(InstanceIpcProtocol.Serializer)
                      ?? throw new ArgumentException("WebView 消息缺少数据。");
        _dispatchWebViewMessage(message);
        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 校验根实例身份并接受一个不阻塞 IPC 的独立任务启动请求。
    /// </summary>
    private async Task<InstanceIpcEnvelope> HandleTaskStartAsync(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        RequireTaskCommandFromRoot(connection);
        var startRequest = request.Data?.ToObject<SoloTaskStartRequest>(InstanceIpcProtocol.Serializer)
                           ?? throw new ArgumentException("独立任务启动请求缺少数据。");
        var response = await _soloTaskExecutionService.StartAsync(startRequest).ConfigureAwait(false);
        return InstanceIpcEnvelope.Response(request, response);
    }

    /// <summary>
    /// 校验根实例身份并停止运行标识匹配的独立任务。
    /// </summary>
    private async Task<InstanceIpcEnvelope> HandleTaskStopAsync(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        RequireTaskCommandFromRoot(connection);
        var stopRequest = request.Data?.ToObject<SoloTaskStopRequest>(InstanceIpcProtocol.Serializer)
                          ?? throw new ArgumentException("独立任务停止请求缺少数据。");
        var response = await _soloTaskExecutionService.StopAsync(stopRequest).ConfigureAwait(false);
        return InstanceIpcEnvelope.Response(request, response);
    }

    /// <summary>
    /// 返回子实例当前独立任务状态，供根实例连接或超时后校正缓存。
    /// </summary>
    private InstanceIpcEnvelope HandleTaskStatusGet(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        RequireTaskCommandFromRoot(connection);
        return InstanceIpcEnvelope.Response(request, _soloTaskExecutionService.GetStatus());
    }

    /// <summary>
    /// 根实例接收已登记子实例主动上报的独立任务状态。
    /// </summary>
    private InstanceIpcEnvelope HandleTaskStatusChanged(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        if (_context.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以接收子实例任务状态。");
        }

        _ = RequireRegisteredEndpoint(connection);
        var status = request.Data?.ToObject<SoloTaskStatusSnapshot>(InstanceIpcProtocol.Serializer)
                     ?? throw new ArgumentException("独立任务状态消息缺少数据。");
        _receiveSoloTaskStatus(connection, status);
        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 根实例登记子实例的对外接口状态，供实例发现使用。
    /// </summary>
    private InstanceIpcEnvelope HandleExternalAccessChanged(
        InstanceConnection connection,
        InstanceIpcEnvelope request)
    {
        if (_context.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以接收子实例的对外接口状态。");
        }

        var endpoint = RequireRegisteredEndpoint(connection);
        var report = request.Data?.ToObject<ExternalAccessReport>(InstanceIpcProtocol.Serializer)
                     ?? throw new ArgumentException("对外接口状态消息缺少数据。");
        _receiveExternalAccessReport(endpoint, report);
        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 根实例接收子实例转发的日志；日志属于哪个实例由连接确定，不使用消息中的内容。
    /// </summary>
    private InstanceIpcEnvelope HandleLogsForward(InstanceConnection connection, InstanceIpcEnvelope request)
    {
        if (_context.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以接收子实例的日志。");
        }

        var endpoint = RequireRegisteredEndpoint(connection);
        var batch = request.Data?.ToObject<InstanceLogBatch>(InstanceIpcProtocol.Serializer)
                    ?? throw new ArgumentException("日志消息缺少数据。");
        _receiveLogs(endpoint, batch);
        return InstanceIpcEnvelope.Response(request);
    }

    /// <summary>
    /// 确认 task.* 控制请求只由根实例发送给子实例。
    /// </summary>
    private void RequireTaskCommandFromRoot(InstanceConnection connection)
    {
        if (_context.InstanceType == BetterGiInstanceType.Primary
            || connection.RemoteEndpoint?.InstanceType != BetterGiInstanceType.Primary)
        {
            throw new InvalidOperationException("只有根实例可以控制 BetterGI 子实例中的独立任务。");
        }
    }

    private InstanceIpcEnvelope CreateOpenResponse(
        InstanceIpcEnvelope request,
        ConnectionOpenDisposition disposition,
        BetterGiInstanceType assignedType)
    {
        return InstanceIpcEnvelope.Response(
            request,
            new ConnectionOpenResponse
            {
                Disposition = disposition,
                AssignedType = assignedType,
                RootProcessId = _context.ProcessId,
                RootSessionId = _context.WindowsSessionId
            });
    }

    private static InstanceEndpoint CreateEndpoint(
        BetterGiInstanceType instanceType,
        int processId,
        int sessionId,
        string? instanceName = null)
    {
        var startedAt = DateTimeOffset.UtcNow;
        try
        {
            using var process = Process.GetProcessById(processId);
            startedAt = new DateTimeOffset(process.StartTime.ToUniversalTime());
        }
        catch (Exception exception) when (exception is ArgumentException
                                          or InvalidOperationException
                                          or System.ComponentModel.Win32Exception)
        {
            // 连接已经证明进程存在；读取启动时间失败不影响连接登记。
        }

        return new InstanceEndpoint
        {
            InstanceType = instanceType,
            ProcessId = processId,
            WindowsSessionId = sessionId,
            StartedAt = startedAt,
            InstanceName = instanceName
        };
    }

    private static InstanceEndpoint RequireRegisteredEndpoint(InstanceConnection connection)
    {
        return connection.RemoteEndpoint
               ?? throw new InvalidOperationException("当前管道连接尚未完成登记。");
    }

    private InstanceIpcEnvelope CacheActivationResponse(
        Guid requestId,
        InstanceIpcEnvelope response)
    {
        _activationResponses.TryAdd(requestId, response);
        if (_activationResponses.Count > 512)
        {
            _activationResponses.Clear();
            _activationResponses.TryAdd(requestId, response);
        }
        return response;
    }

    private static void EnsureSuccessfulResponse(InstanceIpcEnvelope response)
    {
        if (response.Success == true)
        {
            return;
        }

        throw new InvalidOperationException(
            response.ErrorMessage ?? response.ErrorCode ?? "实例 IPC 请求失败。");
    }
}
