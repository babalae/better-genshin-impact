using BetterGenshinImpact.Service.ExternalAccess.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Mcp;

/// <summary>把一个对外操作公开为 MCP 工具，说明、参数和读写标记都取自操作声明。</summary>
/// <param name="operations">执行操作的入口。</param>
/// <param name="operation">对应的操作。</param>
internal sealed partial class ExternalMcpTool(IExternalOperationInvoker operations, ExternalOperation operation) : McpServerTool
{
    /// <inheritdoc />
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToToolName(operation.Id),
        Description = operation.Info.Description,
        InputSchema = JsonSerializer.SerializeToElement(ExternalAccessJson.CreateSchema(operation)),
        Annotations = new ToolAnnotations
        {
            ReadOnlyHint = operation.Info.Permission == ExternalPermission.Read,
            DestructiveHint = operation.Info.Permission is not (ExternalPermission.Read or ExternalPermission.Control)
        }
    };

    /// <inheritdoc />
    public override IReadOnlyList<object> Metadata => [];

    /// <summary>使用这个工具需要的权限。</summary>
    public ExternalPermission Permission => operation.Info.Permission;

    /// <summary>操作 ID 转换为工具名，例如 <c>quickRun.start</c> 转换为 <c>quick_run_start</c>。</summary>
    internal static string ToToolName(string operationId)
        => UpperCaseLetter().Replace(operationId.Replace('.', '_'), match => "_" + match.Value.ToLowerInvariant());

    /// <inheritdoc />
    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var arguments = new JsonObject();
            foreach (var (name, value) in request.Params?.Arguments ?? new Dictionary<string, JsonElement>())
            {
                arguments[name] = JsonSerializer.SerializeToNode(value);
            }

            var result = await operations.InvokeAsync(operation.Id, arguments, cancellationToken).ConfigureAwait(false);
            return new CallToolResult { Content = ToContent(result) };
        }
        catch (ExternalAccessException error)
        {
            return new CallToolResult { IsError = true, Content = ToContent(error.ToDto()) };
        }
    }

    /// <summary>图片以图片内容返回，有说明时附在后面；其他结果以 JSON 文字返回。</summary>
    internal static IList<ContentBlock> ToContent(object? result) => result switch
    {
        ExternalImage { Description: null } image => [ImageContentBlock.FromBytes(image.Bytes, image.ContentType)],
        ExternalImage image => [ImageContentBlock.FromBytes(image.Bytes, image.ContentType), new TextContentBlock { Text = image.Description }],
        null => [new TextContentBlock { Text = "已完成。" }],
        _ => [new TextContentBlock { Text = JsonSerializer.Serialize(result, result.GetType(), ExternalAccessJson.WriteOptions) }]
    };

    /// <summary>匹配需要改写的大写字母。</summary>
    [GeneratedRegex("[A-Z]")]
    private static partial Regex UpperCaseLetter();
}
