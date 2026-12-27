using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.ExternalAccess.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>一次监听提供的接入方式。</summary>
/// <param name="Http">HTTP API。</param>
/// <param name="LogSocket">实时日志 WebSocket，只在主实例提供。</param>
/// <param name="Mcp">MCP。</param>
public sealed record ExternalAccessFeatures(bool Http, bool LogSocket, bool Mcp)
{
    /// <summary>是否启用了任意一种接入方式。</summary>
    public bool IsAnyEnabled => Http || LogSocket || Mcp;

    /// <summary>已启用的接入方式名称，用于显示。</summary>
    public override string ToString() => string.Join("、",
        new[] { Http ? "HTTP API" : null, LogSocket ? "WebSocket 实时日志" : null, Mcp ? "MCP" : null }.OfType<string>());
}

/// <summary>建立仅监听 loopback 的 Web 服务，把各接入方式映射到操作注册表。</summary>
/// <param name="features">要提供的接入方式。</param>
/// <param name="identity">当前实例身份。</param>
/// <param name="tokens">访问令牌。</param>
/// <param name="operations">操作注册表。</param>
/// <param name="events">事件中心。</param>
/// <param name="logSocket">实时日志处理器。</param>
internal sealed class ExternalWebServer(
    ExternalAccessFeatures features,
    ExternalInstanceIdentity identity,
    ExternalAccessTokenService tokens,
    ExternalOperationRegistry operations,
    ExternalEventHub events,
    ExternalLogWebSocketHandler logSocket)
{
    /// <summary>从候选端口中选用第一个可用的端口并开始监听。</summary>
    /// <param name="ports">候选端口，按顺序尝试。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已启动的服务和实际监听的端口。</returns>
    /// <exception cref="InvalidOperationException">候选端口都不可用。</exception>
    public async Task<(WebApplication Application, int Port)> StartAsync(IReadOnlyList<int> ports, CancellationToken ct)
    {
        Exception? lastError = null;
        foreach (var port in ports)
        {
            var app = Build(port);
            try
            {
                await app.StartAsync(ct).ConfigureAwait(false);
                return (app, port);
            }
            catch (Exception exception)
            {
                await app.DisposeAsync().ConfigureAwait(false);
                if (exception is not (IOException or SocketException))
                {
                    throw;
                }

                // 端口被占用，尝试下一个
                lastError = exception;
            }
        }

        throw new InvalidOperationException(ports.Count == 1
            ? $"端口 {ports[0]} 已被占用。"
            : $"端口 {ports[0]}～{ports[^1]} 都已被占用。", lastError);
    }

    /// <summary>
    /// 创建并配置承载外部协议的子 WebApplication。
    /// </summary>
    private WebApplication Build(int port)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(ExternalWebServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(Log.Logger, dispose: false);
        builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(port));
        builder.Services.AddCors();
        if (features.Mcp)
        {
            builder.Services.AddMcpServer()
                .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
                .WithTools(operations.Available.Select(operation => new ExternalMcpTool(operations, operation)));
        }

        var app = builder.Build();
        app.UseExternalAccessChecks(identity, tokens);
        app.UseRouting();
        if (features.Http)
        {
            app.MapExternalApi(operations, events);
        }

        if (features.LogSocket)
        {
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
            app.Map(ExternalHttpPipeline.LogSocketPath, logSocket.HandleAsync);
        }

        if (features.Mcp)
        {
            app.MapMcp("/mcp");
        }

        return app;
    }
}
