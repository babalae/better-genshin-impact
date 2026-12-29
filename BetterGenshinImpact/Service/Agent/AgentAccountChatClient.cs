using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 把模型要做的操作所针对的账号写成账号 ID。模型常常省略账号，表示窗口当前的账号，而用户确认前可能切换窗口中的账号；
/// 收到回复时就固定下来，对话记录、卡片、执行和撤销才针对同一个账号。对话框架只执行它最初收到的参数，所以不能等到生成卡片时再改。
/// </summary>
/// <param name="innerClient">模型客户端。</param>
/// <param name="toolbox">工具清单。</param>
/// <param name="privacy">个人信息替换。</param>
public sealed class AgentAccountChatClient(IChatClient innerClient, AgentToolbox toolbox, AgentPrivacyFilter privacy) : DelegatingChatClient(innerClient)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        await FixAccountsAsync(response.Messages.SelectMany(message => message.Contents), cancellationToken).ConfigureAwait(false);
        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
        {
            await FixAccountsAsync(update.Contents, cancellationToken).ConfigureAwait(false);
            yield return update;
        }
    }

    /// <summary>写明各个调用的账号；直接执行的查询不需要，保持原样。</summary>
    private async Task FixAccountsAsync(IEnumerable<AIContent> contents, CancellationToken ct)
    {
        const string name = ExternalOperationDispatcher.AccountArgument;
        foreach (var call in contents.OfType<FunctionCallContent>())
        {
            if (toolbox.Tools.GetValueOrDefault(call.Name) is not { TakesAccount: true } tool || AgentApprovalPolicy.IsAlwaysDirect(tool.Category))
            {
                continue;
            }

            var arguments = new Dictionary<string, object?>(call.Arguments ?? new Dictionary<string, object?>());
            try
            {
                var text = privacy.Restore(arguments.GetValueOrDefault(name)?.ToString() ?? string.Empty);
                arguments[name] = (await toolbox.Operations.FindAccountAsync(text, ct).ConfigureAwait(false)).Id;
                call.Arguments = arguments;
            }
            catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
            {
                // 没有这个账号，执行时会把同样的原因告诉模型
            }
        }
    }
}
