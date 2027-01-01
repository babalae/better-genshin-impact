using BetterGenshinImpact.Core.Llm;
using Microsoft.Extensions.AI;
using OpenCvSharp;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Llm;

/// <summary>模型的测试结果。</summary>
/// <param name="SupportsTools">能否调用工具。</param>
/// <param name="SupportsImages">能否看图。</param>
/// <param name="ReturnsReasoning">回复时是否带有思考内容。</param>
public sealed record LlmModelTest(bool SupportsTools, bool SupportsImages, bool ReturnsReasoning);

/// <summary>实际调用模型，检查能否回复、调用工具和看图。</summary>
public static class LlmModelTester
{
    /// <summary>单项测试的最长时间；部分模型会先思考较长时间。</summary>
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>测试一个模型。</summary>
    /// <exception cref="Exception">连接不可用，或模型没有回复。</exception>
    public static async Task<LlmModelTest> TestAsync(LlmConnection connection, CancellationToken ct)
    {
        using var client = connection.CreateClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // 1. 回复：收到第一段内容就算通过，思考过程也算；会思考的模型最先返回的就是思考内容
        timeout.CancelAfter(TestTimeout);
        AIContent? reply = null;
        await foreach (var update in client.GetStreamingResponseAsync("请只回复“好”。", cancellationToken: timeout.Token))
        {
            reply = update.Contents.FirstOrDefault(content => content is TextContent { Text.Length: > 0 } or TextReasoningContent { Text.Length: > 0 });
            if (reply is not null)
            {
                break;
            }
        }

        if (reply is null)
        {
            throw new InvalidOperationException("模型没有返回任何内容");
        }

        // 2. 调用工具和看图
        timeout.CancelAfter(TestTimeout);
        var (supportsTools, thinksBeforeCall) = await TestToolsAsync(client, timeout.Token);
        timeout.CancelAfter(TestTimeout);
        var supportsImages = await TestImagesAsync(client, timeout.Token);
        return new LlmModelTest(supportsTools, supportsImages, reply is TextReasoningContent || thinksBeforeCall);
    }

    /// <summary>检查能否调用工具：只看模型是否提出调用，不需要执行。不强制调用，部分服务不支持强制。</summary>
    /// <returns>能否调用工具，以及调用前是否带有思考内容。</returns>
    private static async Task<(bool Supports, bool ReturnsReasoning)> TestToolsAsync(IChatClient client, CancellationToken ct)
    {
        var tool = AIFunctionFactory.CreateDeclaration("get_version", "取得 BetterGI 的版本号",
            JsonSerializer.SerializeToElement(new { type = "object", properties = new { } }));
        try
        {
            var response = await client.GetResponseAsync("BetterGI 现在是什么版本？请调用工具 get_version 查询。",
                new ChatOptions { Tools = [tool] }, ct);
            var contents = response.Messages.SelectMany(message => message.Contents).ToArray();
            return (contents.OfType<FunctionCallContent>().Any(), contents.OfType<TextReasoningContent>().Any(content => content.Text.Length > 0));
        }
        catch (Exception exception) when (LlmErrors.GetStatus(exception) is 400 or 404 or 422 or 501)
        {
            // 普通回复正常，带上工具后请求被拒绝，说明服务或模型不支持工具；网络等其他错误不能说明问题，照常报告
            return (false, false);
        }
    }

    /// <summary>检查能否看图：让模型读出图中的数字。有的服务不报错，而是忽略图片，所以要核对内容。</summary>
    private static async Task<bool> TestImagesAsync(IChatClient client, CancellationToken ct)
    {
        var number = Random.Shared.Next(100, 1000).ToString();
        using var image = new Mat(160, 320, MatType.CV_8UC3, Scalar.White);
        Cv2.PutText(image, number, new Point(40, 115), HersheyFonts.HersheySimplex, 4, Scalar.Black, 8);
        Cv2.ImEncode(".jpg", image, out var bytes);
        try
        {
            var response = await client.GetResponseAsync(new ChatMessage(ChatRole.User,
                [new TextContent("图中的数字是多少？只回答数字。"), new DataContent(bytes, "image/jpeg")]), cancellationToken: ct);
            return response.Text.Contains(number, StringComparison.Ordinal);
        }
        catch (Exception exception) when (LlmErrors.GetStatus(exception) is >= 400 and not (401 or 402 or 403 or 429))
        {
            // 前面的请求正常，带上图片后被拒绝；有的服务此时返回 500。余额和频率等问题与图片无关，照常报告
            return false;
        }
    }
}
