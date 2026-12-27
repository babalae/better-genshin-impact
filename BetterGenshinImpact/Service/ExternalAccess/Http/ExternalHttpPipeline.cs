using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System;
using System.Net;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>所有对外端点共用的请求检查：Host、跨域、实例 ID 和令牌。</summary>
internal static class ExternalHttpPipeline
{
    /// <summary>实时日志 WebSocket 的路径，浏览器不能为它设置请求头，因此只有它接受查询字符串中的令牌。</summary>
    public const string LogSocketPath = "/ws/v1/logs";

    /// <summary>按顺序加入请求检查；必须在路由之前调用，因为实例 ID 前缀要先去掉。</summary>
    /// <param name="app">服务。</param>
    /// <param name="identity">当前实例身份。</param>
    /// <param name="tokens">访问令牌。</param>
    /// <param name="webUiDirectory">网页文件目录；不提供网页时为 null。</param>
    public static void UseExternalAccessChecks(this WebApplication app, ExternalInstanceIdentity identity, ExternalAccessTokenService tokens,
        string? webUiDirectory)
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

        // 3. 核对并去掉地址中的实例 ID
        app.Use(async (context, next) =>
        {
            if (TryRemoveInstancePrefix(context.Request, identity.PathPrefix))
            {
                await next(context);
                return;
            }

            await ExternalHttpEndpoints.WriteErrorAsync(context, new ExternalAccessException(ExternalErrorCodes.InstanceMismatch,
                "这个地址不属于当前实例，请通过主实例重新获取实例地址。", new { instanceId = identity.Id }));
        });

        // 4. 网页文件不需要令牌
        if (webUiDirectory is not null)
        {
            app.UseExternalWebUi(webUiDirectory);
        }

        // 5. 令牌
        app.Use(async (context, next) =>
        {
            if (IsAuthorized(context.Request, tokens))
            {
                await next(context);
                return;
            }

            context.Response.Headers.WWWAuthenticate = "Bearer";
            await ExternalHttpEndpoints.WriteErrorAsync(context,
                new ExternalAccessException(ExternalErrorCodes.Unauthorized, "访问令牌缺失或不正确。"));
        });
    }

    /// <summary>判断请求 Host 是否为 localhost 或 loopback IP。</summary>
    /// <param name="host">HTTP Host 中不含端口的主机部分。</param>
    private static bool IsLoopbackHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
           || IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);

    /// <summary>去掉子实例地址的前缀；主实例没有前缀，因此拒绝带前缀的地址。</summary>
    private static bool TryRemoveInstancePrefix(HttpRequest request, string prefix)
    {
        if (prefix.Length == 0)
        {
            return !request.Path.StartsWithSegments("/i");
        }

        if (!request.Path.StartsWithSegments(prefix, out var remaining))
        {
            return false;
        }

        request.PathBase = request.PathBase.Add(prefix);
        request.Path = remaining;
        return true;
    }

    /// <summary>校验请求中的令牌。</summary>
    private static bool IsAuthorized(HttpRequest request, ExternalAccessTokenService tokens)
        => tokens.IsAuthorized(request.Headers.Authorization)
           || request.Path.Equals(LogSocketPath, StringComparison.OrdinalIgnoreCase) && tokens.IsValid(request.Query["access_token"]);
}
