using Microsoft.Extensions.AI;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>整理发给模型的对话记录。</summary>
internal static class AgentHistory
{
    /// <summary>没有得到结果的调用使用的说明。</summary>
    private const string InterruptedResult = "没有得到结果：回复被中断，操作可能已经执行，需要时先查询状态。";

    /// <summary>
    /// 中断后整理记录，让对话可以继续：确认请求换成普通的调用，没有结果的调用补上说明。
    /// 模型服务要求每个调用都有结果；保留确认答复会让已经允许的操作在下次发送时再执行一次。
    /// </summary>
    /// <param name="messages">中断前的全部记录。</param>
    public static List<ChatMessage> Repair(IEnumerable<ChatMessage> messages)
    {
        var source = messages.ToArray();
        var contents = source.SelectMany(message => message.Contents).ToArray();
        var results = contents.OfType<FunctionResultContent>().GroupBy(result => result.CallId).ToDictionary(group => group.Key, group => group.First());

        var repaired = new List<ChatMessage>();
        var callIds = new HashSet<string>();
        foreach (var message in source)
        {
            // 1. 去掉确认答复和结果，确认请求换成调用；同一个调用只保留第一次
            var kept = message.Contents
                .Where(content => content is not (ToolApprovalResponseContent or FunctionResultContent))
                .Select(content => content is ToolApprovalRequestContent request ? request.ToolCall as FunctionCallContent : content)
                .Where(content => content is not null && (content is not FunctionCallContent call || callIds.Add(call.CallId))).ToArray();
            if (kept.Length == 0)
            {
                continue;
            }

            repaired.Add(new ChatMessage(message.Role, kept!) { AuthorName = message.AuthorName, MessageId = message.MessageId });

            // 2. 结果紧跟在调用之后
            var calls = kept.OfType<FunctionCallContent>().ToArray();
            if (calls.Length > 0)
            {
                repaired.Add(new ChatMessage(ChatRole.Tool, calls.Select(AIContent (call)
                    => results.GetValueOrDefault(call.CallId) ?? new FunctionResultContent(call.CallId, InterruptedResult)).ToArray()));
            }
        }

        return repaired;
    }

    /// <summary>去掉思考内容，中途换成另一个模型时使用：它只对产生它的模型有意义，其他服务可能因此拒绝请求。</summary>
    /// <param name="messages">对话记录。</param>
    public static List<ChatMessage> RemoveReasoning(IEnumerable<ChatMessage> messages) => messages
        .Select(message => new ChatMessage(message.Role, message.Contents.Where(content => content is not TextReasoningContent).ToArray())
        {
            AuthorName = message.AuthorName,
            MessageId = message.MessageId
        })
        .Where(message => message.Contents.Count > 0).ToList();
}
