using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>把 HTTP 请求转换成“操作 ID + JSON 参数”，并把结果和错误转换成 HTTP 响应。</summary>
internal static class ExternalHttpEndpoints
{
    /// <summary>事件流没有事件时发送心跳的间隔，避免中间环节因空闲断开连接。</summary>
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);

    /// <summary>映射全部 HTTP 接口。</summary>
    public static void MapExternalApi(this IEndpointRouteBuilder app, IExternalOperationInvoker operations, ExternalEventHub events)
    {
        var api = app.MapGroup("/api/v1");
        var available = operations.Available.ToDictionary(operation => operation.Id);
        foreach (var route in ExternalHttpRoutes.All.Where(route => available.ContainsKey(route.OperationId)))
        {
            var operation = available[route.OperationId];
            api.MapMethods(route.Pattern, [route.Method], (HttpContext context) => InvokeAsync(context, operations, operation));
        }

        // 只在有人查看时生成，之后不再变化
        var openApi = new Lazy<JsonObject>(() => ExternalOpenApi.Create(operations.Available));
        api.MapGet("/openapi.json", (HttpContext context)
            => context.Response.WriteAsJsonAsync(openApi.Value, ExternalAccessJson.WriteOptions, context.RequestAborted));
        api.MapGet("/events", (HttpContext context) => StreamEventsAsync(context, events));
        app.MapFallback("/api/{**path}", (HttpContext context) => WriteErrorAsync(context,
            new ExternalAccessException(ExternalErrorCodes.NotFound, "没有这个接口，请检查地址和请求方法。")));
    }

    /// <summary>写入 JSON 格式的错误。</summary>
    public static Task WriteErrorAsync(HttpContext context, ExternalAccessException error)
    {
        context.Response.StatusCode = GetStatusCode(error.Code);
        return context.Response.WriteAsJsonAsync(error.ToDto(), ExternalAccessJson.WriteOptions, context.RequestAborted);
    }

    /// <summary>建立令牌没有权限时的错误，说明缺少哪一项。</summary>
    /// <param name="permission">需要的权限。</param>
    public static ExternalAccessException CreateForbidden(ExternalPermission permission) => new(ExternalErrorCodes.Forbidden,
        $"受限令牌没有“{GetPermissionName(permission)}”的权限，可以在软件的“设置 → 本机外部访问服务”中打开。");

    /// <summary>执行一个操作并写入响应。</summary>
    private static async Task InvokeAsync(HttpContext context, IExternalOperationInvoker operations, ExternalOperation operation)
    {
        try
        {
            if (!context.GetPermissions().HasFlag(operation.Info.Permission))
            {
                throw CreateForbidden(operation.Info.Permission);
            }

            var arguments = await ReadArgumentsAsync(context.Request, context.RequestAborted);
            var result = await operations.InvokeAsync(operation.Id, arguments, context.RequestAborted);
            await WriteResultAsync(context, result, operation.Info.StartsBackgroundWork);
        }
        catch (ExternalAccessException error)
        {
            await WriteErrorAsync(context, error);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // 调用方已断开，不需要响应
        }
    }

    /// <summary>把请求体、查询字符串和路径参数合并成一个参数对象；同名时以路径参数为准。</summary>
    private static async Task<JsonObject> ReadArgumentsAsync(HttpRequest request, CancellationToken ct)
    {
        var arguments = await ReadBodyAsync(request, ct);
        foreach (var (name, value) in request.Query)
        {
            arguments[name] = value.ToString();
        }

        foreach (var (name, value) in request.RouteValues)
        {
            arguments[name] = value?.ToString();
        }

        return arguments;
    }

    /// <summary>读取请求体；没有请求体时返回空对象。</summary>
    private static async Task<JsonObject> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is null or 0 && request.Headers.TransferEncoding.Count == 0)
        {
            return new JsonObject();
        }

        try
        {
            return await JsonNode.ParseAsync(request.Body, cancellationToken: ct) as JsonObject
                   ?? throw new ExternalAccessException(ExternalErrorCodes.InvalidArgument, "请求体必须是 JSON 对象。");
        }
        catch (JsonException exception)
        {
            throw new ExternalAccessException(ExternalErrorCodes.InvalidArgument, $"请求体不是有效的 JSON：{exception.Message}");
        }
    }

    /// <summary>写入操作结果。</summary>
    private static async Task WriteResultAsync(HttpContext context, object? result, bool startsBackgroundWork)
    {
        var response = context.Response;
        if (result is ExternalImage image)
        {
            response.ContentType = image.ContentType;
            response.Headers.CacheControl = "no-store";
            await response.Body.WriteAsync(image.Bytes, context.RequestAborted);
            return;
        }

        response.StatusCode = startsBackgroundWork ? StatusCodes.Status202Accepted
            : result is null ? StatusCodes.Status204NoContent
            : StatusCodes.Status200OK;
        if (result is not null)
        {
            await response.WriteAsJsonAsync(result, result.GetType(), ExternalAccessJson.WriteOptions, context.RequestAborted);
        }
    }

    /// <summary>以 SSE 持续推送令牌有权限查看的事件，直到调用方断开或服务停止。</summary>
    private static async Task StreamEventsAsync(HttpContext context, ExternalEventHub events)
    {
        var lifetime = context.RequestServices.GetRequiredService<IHostApplicationLifetime>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        using var subscription = events.Subscribe();
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";

        try
        {
            // 立即发送一行注释，调用方据此得知已经开始接收事件
            await response.WriteAsync(": connected\n\n", cancellation.Token);
            await response.Body.FlushAsync(cancellation.Token);
            var hasEvent = subscription.Reader.WaitToReadAsync(cancellation.Token).AsTask();
            while (true)
            {
                if (await Task.WhenAny(hasEvent, Task.Delay(HeartbeatInterval, cancellation.Token)) != hasEvent)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    await response.WriteAsync(": ping\n\n", cancellation.Token);
                }
                else
                {
                    await hasEvent;
                    while (subscription.Reader.TryRead(out var item))
                    {
                        if ((item.Permissions & context.GetPermissions()) == ExternalPermission.None)
                        {
                            continue;
                        }

                        var json = JsonSerializer.Serialize(item, ExternalAccessJson.WriteOptions);
                        await response.WriteAsync($"event: {item.Type}\ndata: {json}\n\n", cancellation.Token);
                    }

                    hasEvent = subscription.Reader.WaitToReadAsync(cancellation.Token).AsTask();
                }

                await response.Body.FlushAsync(cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 调用方断开或服务停止，属于正常结束
        }
    }

    /// <summary>权限的名称，与设置页一致。</summary>
    private static string GetPermissionName(ExternalPermission permission) => permission switch
    {
        ExternalPermission.Tasks => "运行任务",
        ExternalPermission.Game => "操作游戏",
        ExternalPermission.Plans => "编辑计划",
        ExternalPermission.Settings => "修改账号设置",
        ExternalPermission.Software => "管理软件",
        ExternalPermission.Shutdown => "退出 BetterGI",
        _ => "基本信息"
    };

    /// <summary>错误码对应的 HTTP 状态码。</summary>
    private static int GetStatusCode(string code) => code switch
    {
        ExternalErrorCodes.InvalidArgument => StatusCodes.Status400BadRequest,
        ExternalErrorCodes.Unauthorized => StatusCodes.Status401Unauthorized,
        ExternalErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
        ExternalErrorCodes.NotFound => StatusCodes.Status404NotFound,
        ExternalErrorCodes.InternalError => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status409Conflict
    };
}
