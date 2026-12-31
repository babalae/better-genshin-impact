using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Mcp;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent.Tools;

/// <summary>
/// 把一个操作提供给模型调用，说明和参数取自操作声明，与 MCP 工具的做法相同。
/// 参数中的代号换回原文后再执行，结果去掉个人信息并限制长度后才返回给模型；图片另外保存，结果中只有说明。
/// </summary>
/// <param name="operations">执行操作的入口。</param>
/// <param name="operation">对应的操作。</param>
/// <param name="privacy">个人信息的替换；为 null 时不处理，只用于源码等公开内容。</param>
/// <param name="images">保存返回的图片。</param>
public sealed class AgentTool(IExternalOperationInvoker operations, ExternalOperation operation, AgentPrivacyFilter? privacy, AgentImageStore images) : AIFunction
{
    /// <summary>执行失败时结果的开头，界面据此显示失败。</summary>
    public const string FailurePrefix = "操作失败：";

    /// <summary>单次结果的最大长度，避免一次查询占满对话。</summary>
    private const int MaxResultLength = 12000;

    /// <summary>对应的操作 ID。</summary>
    public string OperationId => operation.Id;

    /// <summary>操作类别。</summary>
    public AgentOperationCategory Category { get; } = AgentApprovalPolicy.GetCategory(operation.Id, operation.Info.Permission);

    /// <summary>请求类型；没有参数时为 null。</summary>
    public Type? RequestType => operation.RequestType;

    /// <summary>是否针对一个账号；没有指定时使用窗口当前的账号。</summary>
    public bool TakesAccount => operation.TakesAccount;

    /// <summary>结果是否为图片；只提供给能看图的模型。</summary>
    public bool ReturnsImage => operation.ResultType == typeof(ExternalImage);

    /// <inheritdoc />
    public override string Name { get; } = ExternalMcpTool.ToToolName(operation.Id);

    /// <inheritdoc />
    public override string Description => operation.Info.Description;

    /// <inheritdoc />
    public override JsonElement JsonSchema { get; } = JsonSerializer.SerializeToElement(ExternalAccessJson.CreateSchema(operation, "用户当前查看的账号"));

    /// <summary>把模型给出的参数转换为操作的参数，代号换回原文。</summary>
    /// <param name="arguments">模型给出的参数。</param>
    /// <param name="privacy">个人信息的替换。</param>
    public static JsonObject ReadArguments(IEnumerable<KeyValuePair<string, object?>>? arguments, AgentPrivacyFilter? privacy)
    {
        var result = new JsonObject();
        foreach (var (name, value) in arguments ?? [])
        {
            var node = JsonSerializer.SerializeToNode(value, AIJsonUtilities.DefaultOptions);
            result[name] = privacy is null ? node : Restore(node, privacy);
        }

        return result;
    }

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        string text;
        try
        {
            // 操作可能同步读取文件，放到后台执行，不影响界面
            var values = ReadArguments(arguments, privacy);
            var result = await Task.Run(() => operations.InvokeAsync(operation.Id, values, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (result is ExternalImage image)
            {
                return images.Add(image);
            }

            text = result switch
            {
                null => "已完成。",
                string content => content,
                _ => JsonSerializer.Serialize(result, result.GetType(), ExternalAccessJson.WriteOptions)
            };
        }
        catch (ExternalAccessException error)
        {
            text = FailurePrefix + JsonSerializer.Serialize(error.ToDto(), ExternalAccessJson.WriteOptions);
        }

        text = privacy?.Mask(text) ?? text;
        return text.Length <= MaxResultLength ? text
            : text[..MaxResultLength] + $"\n…（结果共 {text.Length} 字，这里只有前 {MaxResultLength} 字。需要后面的内容时，请用更具体的参数缩小范围。）";
    }

    /// <summary>把 JSON 中的代号换回原文。</summary>
    private static JsonNode? Restore(JsonNode? node, AgentPrivacyFilter privacy) => node switch
    {
        JsonObject value => new JsonObject(value.Select(item => KeyValuePair.Create(item.Key, Restore(item.Value, privacy)))),
        JsonArray items => new JsonArray(items.Select(item => Restore(item, privacy)).ToArray()),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(privacy.Restore(text)),
        _ => node?.DeepClone()
    };
}
