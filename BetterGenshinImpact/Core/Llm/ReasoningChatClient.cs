using Microsoft.Extensions.AI;
using OpenAI.Chat;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>
/// 把模型的思考内容随对话记录发回 OpenAI 兼容服务。DeepSeek 等模型的思考模式要求带工具的对话原样传回 reasoning_content，缺少时返回 400。
/// Microsoft.Extensions.AI.OpenAI 只读取、不发送这个字段（dotnet/extensions#7525），它支持以后可以去掉这个类。
/// 只有记录中有思考内容时才发送；对话中途换成不接受这个字段的服务时请求可能被拒绝，新开对话即可，暂不处理。
/// </summary>
/// <param name="innerClient">OpenAI 兼容服务的客户端，中间不能再有其他包装。</param>
public sealed class ReasoningChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetResponseAsync(AddReasoning(MergeReplies(messages)), options, cancellationToken);

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(AddReasoning(MergeReplies(messages)), options, cancellationToken);

    /// <summary>
    /// 合并相邻的助手消息：工具调用经用户确认后，框架会把一次回复拆成“思考和文字”与“调用”两条，调用就缺少了思考内容。
    /// </summary>
    /// <param name="messages">对话记录，不会被修改。</param>
    private static List<ChatMessage> MergeReplies(IEnumerable<ChatMessage> messages)
    {
        var merged = new List<ChatMessage>();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Assistant && merged.LastOrDefault() is { } last && last.Role == ChatRole.Assistant)
            {
                merged[^1] = new ChatMessage(ChatRole.Assistant, [.. last.Contents, .. message.Contents]) { AuthorName = last.AuthorName };
            }
            else
            {
                merged.Add(message);
            }
        }

        return merged;
    }

    /// <summary>为有思考内容的助手消息加上 reasoning_content：先转换成 OpenAI 的消息，补上字段后作为原始消息交给客户端直接发送。</summary>
    /// <param name="messages">对话记录。</param>
    private static ChatMessage[] AddReasoning(IEnumerable<ChatMessage> messages) => messages.Select(message =>
    {
        var reasoning = string.Concat(message.Contents.OfType<TextReasoningContent>().Select(content => content.Text));
        if (message.Role != ChatRole.Assistant || reasoning.Length == 0
            || new[] { message }.AsOpenAIChatMessages().ToArray() is not [AssistantChatMessage reply])
        {
            return message;
        }

#pragma warning disable SCME0001 // Patch 是 OpenAI SDK 发送扩展字段的方式，仍标记为实验性
        reply.Patch.Set("$.reasoning_content"u8, reasoning);
#pragma warning restore SCME0001
        return new ChatMessage(message.Role, message.Contents) { RawRepresentation = reply };
    }).ToArray();
}
