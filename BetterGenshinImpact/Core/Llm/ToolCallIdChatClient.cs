using Microsoft.Extensions.AI;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>
/// 改写工具调用的编号，让其他模型开始的对话可以换成 Claude 继续：Anthropic 只接受字母、数字、下划线和连字符，
/// 而有的服务使用 functions.get_time:0 这样的编号。只改变发送的内容，不改变对话记录。
/// </summary>
/// <param name="innerClient">Anthropic 的客户端。</param>
public sealed partial class ToolCallIdChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetResponseAsync(messages.Select(FixIds), options, cancellationToken);

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(messages.Select(FixIds), options, cancellationToken);

    /// <summary>改写一条消息中的编号；调用和结果用同样的办法改写，所以仍然对应。没有要改写的内容时原样返回。</summary>
    private static ChatMessage FixIds(ChatMessage message)
    {
        if (!message.Contents.Any(content => GetCallId(content) is { } id && InvalidCharacter().IsMatch(id)))
        {
            return message;
        }

        var result = message.Clone();
        result.Contents = message.Contents.Select(AIContent (content) => content switch
        {
            FunctionCallContent call => new FunctionCallContent(Fix(call.CallId), call.Name, call.Arguments),
            FunctionResultContent output => new FunctionResultContent(Fix(output.CallId), output.Result),
            _ => content
        }).ToArray();
        return result;
    }

    /// <summary>取得调用或结果的编号；其他内容为 null。</summary>
    private static string? GetCallId(AIContent content) => content switch
    {
        FunctionCallContent call => call.CallId,
        FunctionResultContent result => result.CallId,
        _ => null
    };

    /// <summary>把不接受的字符换成下划线。</summary>
    private static string Fix(string id) => InvalidCharacter().Replace(id, "_");

    /// <summary>Anthropic 不接受的字符。</summary>
    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex InvalidCharacter();
}
