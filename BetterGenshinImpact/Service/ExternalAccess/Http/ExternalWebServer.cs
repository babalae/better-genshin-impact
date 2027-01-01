using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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
/// <param name="LogSocket">实时日志 WebSocket。</param>
/// <param name="Mcp">MCP。</param>
public sealed record ExternalAccessFeatures(bool Http, bool LogSocket, bool Mcp)
{
    /// <summary>是否启用了任意一种接入方式。</summary>
    public bool IsAnyEnabled => Http || LogSocket || Mcp;

    /// <summary>已启用的接入方式名称，用于显示。</summary>
    public override string ToString() => string.Join("、",
        new[] { Http ? "HTTP API" : null, LogSocket ? "WebSocket 实时日志" : null, Mcp ? "MCP" : null }.OfType<string>());
}

/// <summary>建立仅监听 loopback 的 Web 服务，把各接入方式映射到对外操作。</summary>
/// <param name="features">要提供的接入方式。</param>
/// <param name="tokens">访问令牌。</param>
/// <param name="operations">执行操作的入口。</param>
/// <param name="events">事件中心。</param>
/// <param name="logSocket">实时日志处理器。</param>
internal sealed class ExternalWebServer(
    ExternalAccessFeatures features,
    ExternalAccessTokenService tokens,
    IExternalOperationInvoker operations,
    ExternalEventHub events,
    ExternalLogWebSocketHandler logSocket)
{
    /// <summary>开始监听。</summary>
    /// <param name="port">端口。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已启动的服务。</returns>
    /// <exception cref="InvalidOperationException">端口已被占用。</exception>
    public async Task<WebApplication> StartAsync(int port, CancellationToken ct)
    {
        var app = Build(port);
        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
            return app;
        }
        catch (Exception exception)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            if (exception is IOException or SocketException)
            {
                throw new InvalidOperationException($"端口 {port} 已被占用。", exception);
            }

            throw;
        }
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
            var tools = operations.Available.Where(operation => operation.Info.Permission != ExternalPermission.None)
                .Select(operation => new ExternalMcpTool(operations, operation)).ToArray();
            builder.Services.AddMcpServer().WithHttpTransport(options =>
            {
                options.SessionMode = HttpServerSessionMode.Stateless;
                // 无状态时每个请求都会执行；令牌没有权限的工具既不列出，也不能调用。
                // 工具说明会占用外部 AI 的上下文，用户可以用受限令牌减少工具
                options.ConfigureSessionOptions = (context, server, _) =>
                {
                    server.ToolCollection = [];
                    foreach (var tool in tools.Where(tool => context.GetPermissions().HasFlag(tool.Permission)))
                    {
                        server.ToolCollection.Add(tool);
                    }

                    return Task.CompletedTask;
                };
            });
        }

        var app = builder.Build();
        app.UseExternalAccessChecks(tokens);
        app.UseRouting();
        if (features.Http)
        {
            app.MapExternalApi(operations, events);
        }

        if (features.LogSocket)
        {
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
            app.Map(ExternalHttpPipeline.LogSocketPath, (HttpContext context) => context.GetPermissions().HasFlag(ExternalPermission.Software)
                ? logSocket.HandleAsync(context)
                : ExternalHttpEndpoints.WriteErrorAsync(context, ExternalHttpEndpoints.CreateForbidden(ExternalPermission.Software)));
        }

        if (features.Mcp)
        {
            app.MapMcp("/mcp");
        }

        return app;
    }
}
