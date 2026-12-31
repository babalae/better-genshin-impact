using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System;
using System.Net;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>所有对外端点共用的请求检查：Host、跨域和令牌。</summary>
internal static class ExternalHttpPipeline
{
    /// <summary>实时日志 WebSocket 的路径，浏览器不能为它设置请求头，因此只有它接受查询字符串中的令牌。</summary>
    public const string LogSocketPath = "/ws/v1/logs";

    /// <summary>在请求中保存令牌权限时使用的键。</summary>
    private static readonly object AccessLevelKey = new();

    /// <summary>按顺序加入请求检查；必须在路由之前调用。</summary>
    /// <param name="app">服务。</param>
    /// <param name="tokens">访问令牌。</param>
    public static void UseExternalAccessChecks(this WebApplication app, ExternalAccessTokenService tokens)
    {
        // 1. Host 必须是本机回环地址，阻止 DNS rebinding
        app.Use(async (context, next) =>
        {
            if (IsLoopbackHost(context.Request.Host.Host))
            {
                await next(context);
                return;
            }

            await ExternalHttpEndpoints.WriteErrorAsync(context,
                new ExternalAccessException(ExternalErrorCodes.InvalidArgument, "Host 必须是本机回环地址。"));
        });

        // 2. 跨域对所有响应生效，网页才能读到错误内容
        app.UseCors(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());

        // 3. 令牌；只确定调用方是谁，能不能使用某个操作由各接入方式判断
        app.Use(async (context, next) =>
        {
            if (Authorize(context.Request, tokens) is { } level)
            {
                context.Items[AccessLevelKey] = level;
                await next(context);
                return;
            }

            context.Response.Headers.WWWAuthenticate = "Bearer";
            await ExternalHttpEndpoints.WriteErrorAsync(context,
                new ExternalAccessException(ExternalErrorCodes.Unauthorized, "访问令牌缺失或不正确。"));
        });
    }

    /// <summary>本次请求的令牌最高能使用哪一级操作。</summary>
    /// <param name="context">已经通过令牌检查的请求。</param>
    public static ExternalAccessLevel GetAccessLevel(this HttpContext context) => (ExternalAccessLevel)context.Items[AccessLevelKey]!;

    /// <summary>判断请求 Host 是否为 localhost 或 loopback IP。</summary>
    /// <param name="host">HTTP Host 中不含端口的主机部分。</param>
    private static bool IsLoopbackHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
           || IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);

    /// <summary>校验请求中的令牌，返回最高能使用哪一级操作；没有通过时为 null。</summary>
    private static ExternalAccessLevel? Authorize(HttpRequest request, ExternalAccessTokenService tokens)
        => tokens.AuthorizeHeader(request.Headers.Authorization)
           ?? (request.Path.Equals(LogSocketPath, StringComparison.OrdinalIgnoreCase) ? tokens.Authorize(request.Query["access_token"]) : null);
}
