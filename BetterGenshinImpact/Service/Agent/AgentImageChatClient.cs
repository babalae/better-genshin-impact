using BetterGenshinImpact.Service.Agent.Model;
using Microsoft.Extensions.AI;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 发送前把工具截取的画面附到对话中。OpenAI 兼容服务的工具结果只能是文字，所以图片放在结果后面的一条用户消息里，Anthropic 也接受这种写法。
/// 只改变发送的内容，不改变对话记录。只能用于能看图的模型。
/// </summary>
/// <param name="innerClient">模型客户端。</param>
/// <param name="images">截取的画面。</param>
public sealed class AgentImageChatClient(IChatClient innerClient, AgentImageStore images) : DelegatingChatClient(innerClient)
{
    /// <summary>最多附上的数量。每次请求都会重发全部图片，更早的画面多半已经过时，不再发送。</summary>
    private const int MaxImages = 3;

    /// <summary>说明图片的来源，避免模型当成用户发送的内容。</summary>
    private const string ImageNote = "[软件附上的画面，对应上面的截图结果，不是用户发送的]";

    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetResponseAsync(AttachImages(messages), options, cancellationToken);

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(AttachImages(messages), options, cancellationToken);

    /// <summary>在工具结果之后加上对应的图片。</summary>
    /// <param name="messages">对话记录，不会被修改。</param>
    private List<ChatMessage> AttachImages(IEnumerable<ChatMessage> messages)
    {
        var source = messages.ToArray();
        var recent = source.SelectMany(FindImages).TakeLast(MaxImages).ToHashSet();
        var result = new List<ChatMessage>();
        var waiting = new List<AIContent>();
        foreach (var message in source)
        {
            // 同一次回复的全部结果必须连在一起，图片等它们结束后再加
            if (message.Role != ChatRole.Tool)
            {
                AddWaiting();
            }

            result.Add(message);
            waiting.AddRange(FindImages(message).Where(recent.Contains).Select(image => new DataContent(File.ReadAllBytes(image.Path), image.ContentType)));
        }

        AddWaiting();
        return result;

        // 把等待中的图片作为一条消息加入
        void AddWaiting()
        {
            if (waiting.Count > 0)
            {
                result.Add(new ChatMessage(ChatRole.User, [new TextContent(ImageNote), .. waiting]));
                waiting.Clear();
            }
        }
    }

    /// <summary>一条消息中的工具结果对应的图片。</summary>
    private IEnumerable<AgentImage> FindImages(ChatMessage message)
        => message.Contents.OfType<FunctionResultContent>().Select(result => images.Find(result.Result?.ToString())).OfType<AgentImage>();
}
