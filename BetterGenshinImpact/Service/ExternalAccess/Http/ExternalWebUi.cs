using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using System;
using System.IO;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>由主实例直接提供网页版。网页文件不含任何数据，不需要令牌；网页调用接口时仍然需要。</summary>
internal static class ExternalWebUi
{
    /// <summary>网页文件目录，相对程序目录。</summary>
    public const string DirectoryName = "webui";

    /// <summary>不属于网页的地址。</summary>
    private static readonly PathString[] ReservedPaths = ["/api", "/mcp", "/ws"];

    /// <summary>没有网页文件时显示的说明。</summary>
    private const string MissingPage =
        """
        <!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"><title>BetterGI</title></head>
        <body style="font-family:sans-serif;margin:3rem"><h1>没有找到网页版</h1><p>程序目录中没有 webui 文件夹，或其中缺少 index.html。</p></body></html>
        """;

    /// <summary>提供网页；必须在令牌检查之前加入。</summary>
    /// <param name="app">服务。</param>
    /// <param name="directory">网页文件目录。</param>
    public static void UseExternalWebUi(this WebApplication app, string directory) => app.MapWhen(IsPageRequest, page =>
    {
        // 每次都向服务确认是否有新版本，更新软件后不会继续使用旧网页
        page.Use((context, next) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return next(context);
        });
        if (Directory.Exists(directory))
        {
            var files = new PhysicalFileProvider(directory);
            page.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            page.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }

        page.Run(context => WriteIndexAsync(context, Path.Combine(directory, "index.html")));
    });

    /// <summary>是否为打开网页的请求。</summary>
    private static bool IsPageRequest(HttpContext context)
    {
        var request = context.Request;
        return (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
               && !Array.Exists(ReservedPaths, path => request.Path.StartsWithSegments(path));
    }

    /// <summary>没有对应文件的地址是网页内部的页面，由 index.html 处理；缺少的脚本、图片等文件返回 404。</summary>
    private static async Task WriteIndexAsync(HttpContext context, string indexPath)
    {
        var response = context.Response;
        if (Path.HasExtension(context.Request.Path))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        response.ContentType = "text/html; charset=utf-8";
        if (File.Exists(indexPath))
        {
            await response.SendFileAsync(indexPath, context.RequestAborted);
            return;
        }

        response.StatusCode = StatusCodes.Status404NotFound;
        await response.WriteAsync(MissingPage, context.RequestAborted);
    }
}
