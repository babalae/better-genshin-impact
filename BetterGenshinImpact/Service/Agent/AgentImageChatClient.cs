using BetterGenshinImpact.Service.Agent.Model;
using Microsoft.Extensions.AI;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 发送前把图片附到对话中。用户发送的图片放在它的说明后面，一直附上；工具截取的画面只附上最近的几张。
/// OpenAI 兼容服务的工具结果只能是文字，所以画面放在结果后面的一条用户消息里，Anthropic 也接受这种写法。
/// 只改变发送的内容，不改变对话记录。只能用于能看图的模型。
/// </summary>
/// <param name="innerClient">模型客户端。</param>
/// <param name="images">对话中的图片。</param>
public sealed class AgentImageChatClient(IChatClient innerClient, AgentImageStore images) : DelegatingChatClient(innerClient)
{
    /// <summary>最多附上的画面数量。每次请求都会重发全部图片，更早的画面多半已经过时，不再发送。</summary>
    private const int MaxScreens = 3;

    /// <summary>说明画面的来源，避免模型当成用户发送的内容。</summary>
    private const string ScreenNote = "[软件附上的画面，对应上面的截图结果，不是用户发送的]";

    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetResponseAsync(AttachImages(messages), options, cancellationToken);

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(AttachImages(messages), options, cancellationToken);

    /// <summary>加上对话记录中提到的图片。</summary>
    /// <param name="messages">对话记录，不会被修改。</param>
    private List<ChatMessage> AttachImages(IEnumerable<ChatMessage> messages)
    {
        var source = messages.ToArray();
        var recent = source.SelectMany(FindScreens).TakeLast(MaxScreens).ToHashSet();
        var result = new List<ChatMessage>();
        var waiting = new List<AIContent>();
        foreach (var message in source)
        {
            // 同一次回复的全部结果必须连在一起，画面等它们结束后再加
            if (message.Role != ChatRole.Tool)
            {
                AddWaiting();
            }

            result.Add(message.Role == ChatRole.User ? AttachUserImages(message) : message);
            waiting.AddRange(FindScreens(message).Where(recent.Contains).Select(Read));
        }

        AddWaiting();
        return result;

        // 把等待中的画面作为一条消息加入
        void AddWaiting()
        {
            if (waiting.Count > 0)
            {
                result.Add(new ChatMessage(ChatRole.User, [new TextContent(ScreenNote), .. waiting]));
                waiting.Clear();
            }
        }
    }

    /// <summary>在用户的消息中，把图片加到各自的说明后面；没有图片时原样返回。</summary>
    private ChatMessage AttachUserImages(ChatMessage message)
    {
        var contents = message.Contents.SelectMany(IEnumerable<AIContent> (content)
            => content is TextContent text && images.Find(text.Text) is { } image ? [content, Read(image)] : [content]).ToArray();
        if (contents.Length == message.Contents.Count)
        {
            return message;
        }

        var result = message.Clone();
        result.Contents = contents;
        return result;
    }

    /// <summary>读取图片，作为发给模型的内容。</summary>
    private static DataContent Read(AgentImage image) => new(File.ReadAllBytes(image.Path), image.ContentType);

    /// <summary>一条消息中的工具结果对应的画面。</summary>
    private IEnumerable<AgentImage> FindScreens(ChatMessage message)
        => message.Contents.OfType<FunctionResultContent>().Select(result => images.Find(result.Result?.ToString())).OfType<AgentImage>();
}
