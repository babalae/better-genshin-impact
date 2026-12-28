using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.Helpers.Win32;
using Meziantou.Framework.Win32;
using Microsoft.Extensions.AI;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>模型连接的测试结果。</summary>
/// <param name="ReplyDelay">从发送到开始回复的时间。</param>
/// <param name="SupportsTools">模型能否调用工具。</param>
/// <param name="SupportsImages">模型能否看图。</param>
public sealed record AgentConnectionTest(TimeSpan ReplyDelay, bool SupportsTools, bool SupportsImages);

/// <summary>保存、读取和测试助手的模型连接。</summary>
public sealed class AgentConnectionService(AllConfig config)
{
    /// <summary>密钥在 Windows 凭据管理器中的名称。</summary>
    private const string CredentialName = "BetterGenshinImpact_AgentLlm";

    /// <summary>单项测试的最长时间；部分模型会先思考较长时间。</summary>
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>已读取的密钥；还没有读取时为 null。</summary>
    private string? _apiKey;

    /// <summary>读取已保存的连接；还没有连接时模型为空。</summary>
    public LlmConnection Load()
    {
        _apiKey ??= CredentialManagerHelper.ReadCredential(CredentialName)?.Password ?? string.Empty;
        var settings = config.AgentConfig;
        return new LlmConnection(LlmProvider.Normalize(settings.Provider), settings.Endpoint, _apiKey, settings.Model);
    }

    /// <summary>保存连接。</summary>
    /// <param name="connection">连接。</param>
    /// <param name="test">这个连接的测试结果。</param>
    public void Save(LlmConnection connection, AgentConnectionTest test)
    {
        _apiKey = connection.ApiKey.Trim();
        if (_apiKey.Length == 0)
        {
            CredentialManagerHelper.DeleteCredential(CredentialName);
        }
        else
        {
            CredentialManagerHelper.SaveCredential(CredentialName, connection.Provider, _apiKey, "BetterGI AI 助手的模型密钥",
                CredentialPersistence.LocalMachine);
        }

        var settings = config.AgentConfig;
        settings.Provider = connection.Provider;
        settings.Endpoint = connection.Endpoint.Trim();
        settings.SupportsTools = test.SupportsTools;
        settings.SupportsImages = test.SupportsImages;
        settings.Model = connection.Model.Trim();
    }

    /// <summary>
    /// 取得自动连招正在使用的连接；没有配置，或使用发鱼站时为 null。发鱼站会按自己的清单重建提示词和工具，不能用于助手。
    /// </summary>
    public LlmConnection? FindAutoComboConnection()
    {
        var combo = config.AutoComboBuildConfig;
        var provider = AutoComboLlmProvider.Normalize(combo.Provider);
        return provider == AutoComboLlmProvider.FishRelief || string.IsNullOrWhiteSpace(combo.ModelName)
            ? null
            : new LlmConnection(LlmProvider.Normalize(provider), combo.PlanningLlmEndpoint ?? string.Empty, combo.ApiKey ?? string.Empty, combo.ModelName);
    }

    /// <summary>取得服务提供的模型。</summary>
    /// <returns>模型名称，以及应改为的服务地址；不需要改时为 null。</returns>
    public Task<(List<string> Models, string? CorrectedEndpoint)> FetchModelsAsync(LlmConnection connection, CancellationToken ct)
        => LlmModelListFetcher.FetchAsync(connection.Provider, connection.ResolveEndpoint(), connection.ApiKey.Trim(), triesAlternatives: true, ct);

    /// <summary>实际调用模型，检查能否回复、调用工具和看图。</summary>
    /// <exception cref="Exception">连接不可用。</exception>
    public async Task<AgentConnectionTest> TestAsync(LlmConnection connection, CancellationToken ct)
    {
        using var client = connection.CreateClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // 1. 回复：收到第一段内容就算通过，思考过程也算
        timeout.CancelAfter(TestTimeout);
        var startedAt = Stopwatch.GetTimestamp();
        var hasReply = false;
        await foreach (var update in client.GetStreamingResponseAsync("请只回复“好”。", cancellationToken: timeout.Token))
        {
            if (update.Contents.Any(content => content is TextContent { Text.Length: > 0 } or TextReasoningContent { Text.Length: > 0 }))
            {
                hasReply = true;
                break;
            }
        }

        if (!hasReply)
        {
            throw new InvalidOperationException("模型没有返回任何内容");
        }

        var delay = Stopwatch.GetElapsedTime(startedAt);

        // 2. 调用工具和看图
        timeout.CancelAfter(TestTimeout);
        var supportsTools = await TestToolsAsync(client, timeout.Token);
        timeout.CancelAfter(TestTimeout);
        return new AgentConnectionTest(delay, supportsTools, await TestImagesAsync(client, timeout.Token));
    }

    /// <summary>检查能否调用工具：只看模型是否提出调用，不需要执行。不强制调用，部分服务不支持强制。</summary>
    private static async Task<bool> TestToolsAsync(IChatClient client, CancellationToken ct)
    {
        var tool = AIFunctionFactory.CreateDeclaration("get_version", "取得 BetterGI 的版本号",
            JsonSerializer.SerializeToElement(new { type = "object", properties = new { } }));
        try
        {
            var response = await client.GetResponseAsync("BetterGI 现在是什么版本？请调用工具 get_version 查询。",
                new ChatOptions { Tools = [tool] }, ct);
            return response.Messages.SelectMany(message => message.Contents).Any(content => content is FunctionCallContent);
        }
        catch (Exception exception) when (LlmErrors.GetStatus(exception) is 400 or 404 or 422 or 501)
        {
            // 普通回复正常，带上工具后请求被拒绝，说明服务或模型不支持工具；网络等其他错误不能说明问题，照常报告
            return false;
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
