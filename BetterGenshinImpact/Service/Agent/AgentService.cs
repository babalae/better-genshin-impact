using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// AI 助手的对话：发送、插话、停止、确认、撤销和保存。一次只处理一个对话，见 Docs/design/ai-agent.md。
/// 对话内容直接绑定到界面，所有方法都要在界面线程调用。
/// </summary>
/// <param name="config">全部设置。</param>
/// <param name="toolbox">工具。</param>
/// <param name="describer">生成确认卡片的内容。</param>
/// <param name="undo">撤销修改。</param>
/// <param name="privacy">个人信息的替换。</param>
/// <param name="images">对话中的图片。</param>
/// <param name="runs">更新运行卡片。</param>
/// <param name="gameLog">把助手做的事写进账号的日志。</param>
/// <param name="store">对话文件。</param>
/// <param name="createClient">创建模型客户端。</param>
/// <param name="logger">日志。</param>
public sealed partial class AgentService(AllConfig config, AgentToolbox toolbox, AgentApprovalDescriber describer,
    AgentChangeUndo undo, AgentPrivacyFilter privacy, AgentImageStore images, AgentRunTracker runs, AgentGameLog gameLog, AgentConversationStore store, Func<LlmConnection, IChatClient> createClient, ILogger<AgentService> logger) : ObservableObject
{
    /// <summary>标题的最大长度。</summary>
    private const int MaxTitleLength = 30;

    /// <summary>步骤中保留的结果长度，只用于显示。</summary>
    private const int MaxStepResultLength = 2000;

    /// <summary>用户附上的游戏画面的最大宽度，看得清小字，又不会太大。</summary>
    private const int MaxScreenWidth = 1920;

    /// <summary>用户没有允许时告诉模型的原因。</summary>
    private const string RejectedReason = "用户没有允许这个操作。";

    /// <summary>当前对话。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mode))]
    private AgentConversation _conversation = new();

    /// <summary>是否正在回复。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>停止当前回复。</summary>
    private CancellationTokenSource? _cancellation;

    /// <summary>当前或最近一次回复，插话时等它停下。</summary>
    private Task _reply = Task.CompletedTask;

    /// <summary>当前回复是否因为用户插话而停下；此时不显示“已停止”。</summary>
    private bool _isInterrupted;

    /// <summary>更新当前对话中的运行卡片，换成别的对话时取消。</summary>
    private CancellationTokenSource _following = new();

    /// <summary>完成一次会产生影响的操作后触发，界面据此带用户看到改动。</summary>
    public event Action<AgentApproval>? Performed;

    /// <summary>当前对话使用的模式。</summary>
    public AgentPermissionMode Mode => Conversation.IsUnrestricted ? AgentPermissionMode.Unrestricted : config.AgentConfig.Mode;

    /// <summary>当前对话中等待用户决定的操作。</summary>
    private IEnumerable<AgentApproval> PendingApprovals
        => Conversation.Items.OfType<AgentApproval>().Where(item => item.Status == AgentApprovalStatus.Pending);

    /// <summary>新开一个对话。</summary>
    public void StartNew()
    {
        if (!IsBusy)
        {
            Conversation = new AgentConversation();
        }
    }

    /// <summary>列出历史对话。</summary>
    public Task<IReadOnlyList<AgentConversationSummary>> ListAsync() => store.ListAsync();

    /// <summary>打开历史对话。</summary>
    /// <returns>是否成功。</returns>
    public async Task<bool> OpenAsync(string id)
    {
        if (IsBusy || await store.LoadAsync(id) is not { } conversation || IsBusy)
        {
            return false;
        }

        Conversation = conversation;
        return true;
    }

    /// <summary>删除历史对话；正在显示的对话删除后换成新对话。</summary>
    public void Delete(string id)
    {
        if (Conversation.Id == id)
        {
            if (IsBusy)
            {
                return;
            }

            StartNew();
        }

        store.Delete(id);
    }

    /// <summary>删除全部对话；正在显示的换成新对话，它不再更新，也不会再写回。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>清理结果。</returns>
    /// <exception cref="InvalidOperationException">正在回复。</exception>
    public Task<StorageCleanupResult> ClearAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            throw new InvalidOperationException("AI 助手正在回复，请等它说完或先停止。");
        }

        StartNew();
        return store.ClearAsync(ct);
    }

    /// <summary>停止当前回复，不影响已经开始的任务。</summary>
    public void Stop() => _cancellation?.Cancel();

    /// <summary>换成另一个对话：停止更新原来的运行卡片，接着更新新对话中还没有结束的。</summary>
    partial void OnConversationChanged(AgentConversation value)
    {
        _following.Cancel();
        _following = new CancellationTokenSource();
        foreach (var run in value.Items.OfType<AgentRun>().Where(run => run.IsActive).ToArray())
        {
            _ = FollowAsync(value, run);
        }
    }

    /// <summary>更新一张运行卡片，结束后保存。</summary>
    private async Task FollowAsync(AgentConversation conversation, AgentRun run)
    {
        try
        {
            await runs.FollowAsync(run, _following.Token);
            store.Save(conversation);
        }
        catch (OperationCanceledException)
        {
            // 换成了别的对话，再次打开时继续
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "更新运行卡片失败");
        }
    }

    /// <summary>停止卡片上的运行。</summary>
    public Task StopRunAsync(AgentRun run) => runs.StopAsync(run);

    /// <summary>
    /// 发送一条消息。之前提出、还没有开始的操作都不再执行；正在回复时停下，再按新的话继续，已经开始的任务不受影响。
    /// </summary>
    /// <param name="text">文字；有图片时可以为空。</param>
    /// <param name="attachments">一起发送的图片。</param>
    public async Task SendAsync(string text, params IReadOnlyList<ExternalImage> attachments)
    {
        text = text.Trim();
        if (text.Length == 0 && attachments.Count == 0)
        {
            return;
        }

        images.Open(store.GetImageDirectory(Conversation.Id));
        var message = new AgentUserMessage { Text = text, Images = attachments.Select(images.Save).ToArray(), IsPending = true };
        RejectUnstarted();
        if (Conversation.Title.Length == 0)
        {
            var title = text.Length > 0 ? text.ReplaceLineEndings(" ") : "图片";
            Conversation.Title = title.Length > MaxTitleLength ? title[..MaxTitleLength] + "…" : title;
        }

        Conversation.Items.Add(message);

        // 连续插话时，后面的话可能已经随前面的一起交给模型，不用再停下
        while (IsBusy && message.IsPending)
        {
            _isInterrupted = true;
            Stop();
            await _reply;
        }

        if (message.IsPending)
        {
            // 等待停下期间可能又提出了操作
            RejectUnstarted();
            await RunAsync();
        }
    }

    /// <summary>
    /// 不执行之前提出、还没有开始的操作，包括等待确认的，以及不用问或已经允许、但在等其他操作确认的。
    /// 用户说了新的话，就以新的话为准；结果随这句话一起告诉模型，仍然需要时由它重新提出
    /// </summary>
    private void RejectUnstarted()
    {
        foreach (var approval in Conversation.Items.OfType<AgentApproval>().Where(item => !item.IsAnswered))
        {
            approval.Status = AgentApprovalStatus.Rejected;
        }
    }

    /// <summary>截取窗口当前账号的游戏画面，由用户随下一句话发送。</summary>
    /// <exception cref="ExternalAccessException">游戏没有打开，或现在看不到画面。</exception>
    public async Task<ExternalImage> CaptureScreenAsync()
    {
        // 入口第一次使用时要在界面线程建立；截取本身放到后台，不影响界面
        var operations = toolbox.Operations;
        return (ExternalImage)(await Task.Run(() => operations.InvokeAsync("runtime.screenshot", new JsonObject { ["maxWidth"] = MaxScreenWidth })))!;
    }

    /// <summary>从中断的地方继续。</summary>
    public Task RetryAsync() => IsBusy || PendingApprovals.Any() ? Task.CompletedTask : RunAsync();

    /// <summary>
    /// 切换模式。完全放行只对当前对话有效，其余对之后的对话也有效。
    /// 等待确认的操作按新的模式重新判断，不用再问的立即执行；正在回复时，之后提出的操作使用新的模式。
    /// </summary>
    /// <param name="mode">新的模式。</param>
    public async Task SetModeAsync(AgentPermissionMode mode)
    {
        Conversation.IsUnrestricted = mode == AgentPermissionMode.Unrestricted;
        if (!Conversation.IsUnrestricted)
        {
            config.AgentConfig.Mode = mode;
        }

        OnPropertyChanged(nameof(Mode));
        if (IsBusy)
        {
            return;
        }

        var released = PendingApprovals.Where(item => !RequiresApproval(item.OperationId, item.Category)).ToArray();
        foreach (var approval in released)
        {
            approval.Status = AgentApprovalStatus.Approved;
        }

        if (released.Length > 0)
        {
            await ContinueAsync();
        }
    }

    /// <summary>允许或不允许一个操作；同一次提出的操作全部决定后继续。</summary>
    /// <param name="approval">等待确认的操作。</param>
    /// <param name="isAllowed">是否允许。</param>
    public async Task DecideAsync(AgentApproval approval, bool isAllowed)
    {
        if (IsBusy || approval.Status != AgentApprovalStatus.Pending)
        {
            return;
        }

        approval.Status = isAllowed ? AgentApprovalStatus.Approved : AgentApprovalStatus.Rejected;
        if (isAllowed && approval.GrantsConversation)
        {
            Conversation.GrantedCategories.Add(approval.Category);
            foreach (var other in PendingApprovals.Where(item => item.GrantsConversation && item.Category == approval.Category).ToArray())
            {
                other.Status = AgentApprovalStatus.Approved;
            }
        }

        await ContinueAsync();
    }

    /// <summary>用户作出决定后继续；同一次提出的操作还有没决定的，先等着。</summary>
    private async Task ContinueAsync()
    {
        if (PendingApprovals.Any())
        {
            store.Save(Conversation);
            return;
        }

        await RunAsync();
    }

    /// <summary>这个操作现在执行前是否要问用户。</summary>
    private bool RequiresApproval(string operationId, AgentOperationCategory category)
        => AgentApprovalPolicy.RequiresApproval(operationId, category, Mode, config.AgentConfig, Conversation.GrantedCategories);

    /// <summary>撤销一次修改；之后又被改过时不覆盖，只说明原因。</summary>
    public async Task UndoAsync(AgentApproval approval)
    {
        if (!approval.CanUndo || approval.Backup is not { } backup)
        {
            return;
        }

        try
        {
            if (await undo.RestoreAsync(approval.OperationId, backup))
            {
                approval.Status = AgentApprovalStatus.Undone;
                approval.Message = null;
            }
            else
            {
                approval.Message = "这些内容之后又被修改过，没有撤销。";
            }
        }
        catch (Exception exception)
        {
            approval.Message = $"撤销失败：{exception.Message}";
        }

        store.Save(Conversation);
    }

    /// <summary>请求模型回复，并记下这次回复，供插话时等待。</summary>
    private Task RunAsync() => _reply = ReplyAsync();

    /// <summary>
    /// 请求模型回复，直到它说完，或有操作要等用户确认。停止和出错都不抛出异常，写成对话中的一条提示。
    /// </summary>
    private async Task ReplyAsync()
    {
        IsBusy = true;
        _isInterrupted = false;
        using var cancellation = _cancellation = new CancellationTokenSource();
        var conversation = Conversation;
        foreach (var notice in conversation.Items.OfType<AgentNotice>())
        {
            notice.CanRetry = false;
        }

        try
        {
            // 1. 准备：每次都按当前设置建立，切换模型和确认方式后立即生效
            var selection = config.LlmConfig.Find(config.AgentConfig.SelectedModel)
                ?? throw new InvalidOperationException("还没有添加模型，请在输入框右下角添加。");
            var supportsImages = selection.Model.SupportsImages == true;
            images.Open(store.GetImageDirectory(conversation.Id));
            await privacy.RefreshAsync(cancellation.Token);
            var modelClient = new AgentAccountChatClient(createClient(selection.Connect()), toolbox, privacy);
            using IChatClient client = supportsImages ? new AgentImageChatClient(modelClient, images) : modelClient;
            var history = new InMemoryChatHistoryProvider();
            var agent = CreateAgent(client, history, selection.Model);
            var session = conversation.Session is { } saved
                ? await agent.DeserializeSessionAsync(saved, cancellationToken: cancellation.Token)
                : await agent.CreateSessionAsync(cancellation.Token);
            if (conversation.Model is { } previous && previous != selection.Reference)
            {
                history.SetMessages(session, AgentHistory.RemoveReasoning(history.GetMessages(session)));
            }

            conversation.Model = selection.Reference;

            // 2. 对话：模型提出的操作由程序判断能否直接执行，能执行的立即答复并继续。个人信息的替换规则已经更新，现在才生成消息
            try
            {
                for (var messages = await CreateMessagesAsync(cancellation.Token); messages.Count > 0 || NeedsReply(history, session);)
                {
                    var requests = await StreamAsync(agent, session, history, messages, conversation, cancellation.Token);
                    if (requests.Count == 0)
                    {
                        break;
                    }

                    await AddApprovalsAsync(conversation, requests, cancellation.Token);
                    if (PendingApprovals.Any())
                    {
                        break;
                    }

                    messages = await CreateMessagesAsync(cancellation.Token);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // 刚提出、还没有开始的操作不再执行，否则会在用户说出新的要求之后才执行
                DropUnstarted(conversation);
                history.SetMessages(session, AgentHistory.Repair(history.GetMessages(session)));
                throw;
            }
            finally
            {
                conversation.Session = await agent.SerializeSessionAsync(session);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_isInterrupted)
            {
                conversation.Items.Add(new AgentNotice { Text = "已停止。", CanRetry = true });
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "AI 助手回复失败");
            conversation.Items.Add(new AgentNotice { Text = privacy.Mask(LlmErrors.Describe(exception)), IsError = true, CanRetry = true });
        }
        finally
        {
            FinishItems(conversation);
            FailUnfinished(conversation);
            conversation.UpdatedAt = DateTimeOffset.Now;
            store.Save(conversation);
            _cancellation = null;
            IsBusy = false;
        }
    }

    /// <summary>建立对话框架的助手；不能调用工具的模型只聊天，没有测试过的按能调用工具、不能看图处理。</summary>
    private ChatClientAgent CreateAgent(IChatClient client, ChatHistoryProvider history, LlmModel model) => new(client, new ChatClientAgentOptions
    {
        Name = "BetterGI",
        ChatHistoryProvider = history,
        ChatOptions = new ChatOptions
        {
            Instructions = AgentPrompt.Create(DateTimeOffset.Now, model.SupportsImages == true, Mode),
            Tools = model.SupportsTools != false ? toolbox.CreateModelTools(model.SupportsImages == true) : null
        }
    });

    /// <summary>没有新消息时，模型是否还欠一次回复：最后一条不是它说的话。</summary>
    private static bool NeedsReply(InMemoryChatHistoryProvider history, AgentSession session)
        => history.GetMessages(session).LastOrDefault() is { } last && last.Role != ChatRole.Assistant;

    /// <summary>请求一次回复，边收边显示。</summary>
    /// <returns>需要确认的操作；没有时说明已经说完。</returns>
    private async Task<IReadOnlyList<ToolApprovalRequestContent>> StreamAsync(ChatClientAgent agent, AgentSession session,
        InMemoryChatHistoryProvider history, List<ChatMessage> messages, AgentConversation conversation, CancellationToken ct)
    {
        var before = history.GetMessages(session).ToArray();
        var updates = new List<AgentResponseUpdate>();
        var requests = new List<ToolApprovalRequestContent>();
        try
        {
            await foreach (var update in agent.RunStreamingAsync(messages, session, cancellationToken: ct))
            {
                updates.Add(update);
                foreach (var content in update.Contents)
                {
                    if (content is ToolApprovalRequestContent request)
                    {
                        requests.Add(request);
                    }
                    else
                    {
                        await ShowAsync(conversation, content);
                    }
                }

                if (update.FinishReason == ChatFinishReason.Length)
                {
                    conversation.Items.Add(new AgentNotice { Text = "回复太长，被模型服务截断了。" });
                }
            }

            ct.ThrowIfCancellationRequested();
            return requests;
        }
        catch
        {
            // 中断时框架不保存这一次的内容，自己补上，之后才能接着说
            history.SetMessages(session, AgentHistory.Repair([.. before, .. messages, .. updates.ToAgentResponse().Messages]));
            throw;
        }
    }

    /// <summary>把收到的内容显示到对话中。</summary>
    private async Task ShowAsync(AgentConversation conversation, AIContent content)
    {
        switch (content)
        {
            case TextContent { Text.Length: > 0 } text:
                if (conversation.Items.LastOrDefault() is not AgentReply { IsStreaming: true } reply)
                {
                    // 空白不单独成为一段
                    if (string.IsNullOrWhiteSpace(text.Text))
                    {
                        return;
                    }

                    FinishItems(conversation);
                    conversation.Items.Add(reply = new AgentReply { IsStreaming = true });
                }

                // 代号可能分在两段中，拼好后整体换回
                reply.Text = privacy.Restore(reply.Text + text.Text);
                break;

            case FunctionCallContent call when FindApproval(conversation, call.CallId) is null && FindStep(conversation, call.CallId) is null:
                await AddStepAsync(conversation, call);
                break;

            case FunctionResultContent result:
                await CompleteAsync(conversation, result);
                break;
        }
    }

    /// <summary>添加一个直接执行的步骤，与前面连续的步骤放在一起。</summary>
    private async Task AddStepAsync(AgentConversation conversation, FunctionCallContent call)
    {
        if (conversation.Items.LastOrDefault() is not AgentStepGroup group)
        {
            FinishItems(conversation);
            conversation.Items.Add(group = new AgentStepGroup());
        }

        var tool = toolbox.Tools.GetValueOrDefault(call.Name);
        var title = tool is null ? call.Name : AgentApprovalDescriber.GetTitle(tool.OperationId, tool.Description);
        var arguments = AgentTool.ReadArguments(call.Arguments, privacy);
        group.Steps.Add(new AgentStep
        {
            CallId = call.CallId,
            OperationId = tool?.OperationId ?? call.Name,
            Title = title,
            Arguments = AgentApprovalDescriber.FormatArguments(tool?.OperationId, arguments)
        });
        group.IsRunning = true;
        group.Summary = string.Join("、", group.Steps.Select(step => step.Title).Distinct());

        // 停止和暂停不用确认，但会影响游戏，也写进日志
        if (tool is { Category: AgentOperationCategory.Halt })
        {
            gameLog.Write(await FindAccountIdAsync(tool, arguments), title);
        }
    }

    /// <summary>记录一个步骤或已确认操作的结果。</summary>
    private async Task CompleteAsync(AgentConversation conversation, FunctionResultContent result)
    {
        var text = privacy.Restore(result.Result?.ToString() ?? string.Empty);
        var isFailed = result.Exception is not null || text.StartsWith(AgentTool.FailurePrefix, StringComparison.Ordinal);
        if (FindApproval(conversation, result.CallId) is { } approval)
        {
            if (approval.Status == AgentApprovalStatus.Approved)
            {
                approval.Status = isFailed ? AgentApprovalStatus.Failed : AgentApprovalStatus.Completed;
                approval.Message = isFailed ? ReadFailure(text) : null;
                approval.Image = images.Find(text);
                if (!isFailed)
                {
                    AddRuns(conversation, approval, text);
                    Performed?.Invoke(approval);
                    if (approval.Backup is { } backup)
                    {
                        approval.Backup = await undo.CompleteAsync(approval.OperationId, backup);
                        store.Save(conversation);
                    }
                }
            }

            return;
        }

        if (FindStep(conversation, result.CallId) is { } step)
        {
            step.Result = text.Length > MaxStepResultLength ? text[..MaxStepResultLength] + "…" : text;
            step.Status = isFailed ? AgentStepStatus.Failed : AgentStepStatus.Completed;
            // 步骤都有结果后，等的是模型思考，这一行不再显示为正在执行
            var group = conversation.Items.OfType<AgentStepGroup>().Last(item => item.Steps.Contains(step));
            group.IsRunning = group.Steps.Any(item => item.Status == AgentStepStatus.Running);
        }
    }

    /// <summary>为刚启动的运行添加卡片，放在启动它的操作之后。</summary>
    private void AddRuns(AgentConversation conversation, AgentApproval approval, string result)
    {
        var index = conversation.Items.IndexOf(approval);
        foreach (var run in AgentRunTracker.ReadRuns(approval, result))
        {
            conversation.Items.Insert(++index, run);
            if (conversation == Conversation)
            {
                _ = FollowAsync(conversation, run);
            }
        }
    }

    /// <summary>找到操作针对的账号；与账号无关或找不到时为 null。</summary>
    private async Task<string?> FindAccountIdAsync(AgentTool? tool, JsonObject arguments)
    {
        if (tool is not { TakesAccount: true })
        {
            return null;
        }

        try
        {
            return (await toolbox.Operations.FindAccountAsync(arguments[ExternalOperationDispatcher.AccountArgument]?.ToString())).Id;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 为会产生影响的操作添加卡片。按当前模式不用问的直接执行，仍显示卡片，让用户看到做了什么并能撤销。
    /// </summary>
    private async Task AddApprovalsAsync(AgentConversation conversation, IReadOnlyList<ToolApprovalRequestContent> requests, CancellationToken ct)
    {
        FinishItems(conversation);
        foreach (var request in requests)
        {
            var call = (FunctionCallContent)request.ToolCall;
            var tool = toolbox.Tools.GetValueOrDefault(call.Name);
            var operationId = tool?.OperationId ?? call.Name;
            var category = tool?.Category ?? AgentOperationCategory.Destructive;
            var arguments = AgentTool.ReadArguments(call.Arguments, privacy);
            var rows = tool is null ? [] : await describer.DescribeAsync(tool, arguments, ct);
            var accountId = await FindAccountIdAsync(tool, arguments);
            // 准备卡片时用户可能切换模式，所以最后才判断
            var needsApproval = RequiresApproval(operationId, category);
            conversation.Items.Add(new AgentApproval
            {
                CallId = call.CallId,
                AccountId = accountId,
                OperationId = operationId,
                Category = category,
                Title = tool is null ? call.Name : AgentApprovalDescriber.GetTitle(tool.OperationId, tool.Description),
                Rows = rows,
                Request = JsonSerializer.SerializeToElement<AIContent>(request, AgentAbstractionsJsonUtilities.DefaultOptions),
                GrantsConversation = AgentApprovalPolicy.GetApproval(operationId, category, Mode, config.AgentConfig) == AgentApprovalMode.OncePerConversation,
                OffersAuto = Mode == AgentPermissionMode.Confirm
                    && AgentApprovalPolicy.GetApproval(operationId, category, AgentPermissionMode.Auto, config.AgentConfig) == AgentApprovalMode.Direct,
                // 看画面和操作键鼠会反复进行，不用问时只占一行，不刷屏；启动的运行另有卡片，也只占一行
                IsCompact = !needsApproval && (category is AgentOperationCategory.Screen or AgentOperationCategory.Input || AgentRunTracker.IsStart(operationId)),
                Status = needsApproval ? AgentApprovalStatus.Pending : AgentApprovalStatus.Approved
            });
        }
    }

    /// <summary>生成要交给模型的消息：用户的决定和说的话，每项只交一次。已经要求停下时不再生成，留给下一次回复。</summary>
    private async Task<List<ChatMessage>> CreateMessagesAsync(CancellationToken ct)
    {
        // 1. 操作马上要执行，现在才备份：等待确认期间用户可能自己改过，撤销要回到执行前的样子，而不是提出时的样子
        foreach (var approval in Conversation.Items.OfType<AgentApproval>().Where(item => item is { IsAnswered: false, Status: AgentApprovalStatus.Approved }).ToArray())
        {
            var call = (FunctionCallContent)ReadRequest(approval).ToolCall;
            approval.Backup = await undo.BackupAsync(approval.OperationId, AgentTool.ReadArguments(call.Arguments, privacy), ct);
        }

        // 2. 从这里到返回都不等待，不会漏掉停止请求
        ct.ThrowIfCancellationRequested();
        var messages = CreateApprovalAnswers();
        foreach (var message in Conversation.Items.OfType<AgentUserMessage>().Where(item => item.IsPending))
        {
            // 图片只写说明，发送时再附上，对话记录中没有图片内容
            var contents = message.Images.Select(AIContent (image) => new TextContent(AgentImageStore.Describe(image)));
            messages.Add(new ChatMessage(ChatRole.User, message.Text.Length > 0 ? [new TextContent(privacy.Mask(message.Text)), .. contents] : [.. contents]));
            message.IsPending = false;
        }

        return messages;
    }

    /// <summary>把用户已经作出的决定交还给对话框架，允许的操作随后执行。</summary>
    private List<ChatMessage> CreateApprovalAnswers()
    {
        var answers = new List<AIContent>();
        foreach (var approval in Conversation.Items.OfType<AgentApproval>().Where(item => !item.IsAnswered && item.Status != AgentApprovalStatus.Pending))
        {
            var request = ReadRequest(approval);
            answers.Add(approval.Status == AgentApprovalStatus.Approved ? request.CreateResponse(true) : request.CreateResponse(false, RejectedReason));
            approval.IsAnswered = true;
            // 看画面不影响游戏，不写进日志
            if (approval is { Status: AgentApprovalStatus.Approved, Category: not AgentOperationCategory.Screen })
            {
                gameLog.Write(approval);
            }
        }

        return answers.Count == 0 ? [] : [new ChatMessage(ChatRole.User, answers)];
    }

    /// <summary>读取卡片对应的确认请求。</summary>
    private static ToolApprovalRequestContent ReadRequest(AgentApproval approval)
        => (ToolApprovalRequestContent)approval.Request.Deserialize<AIContent>(AgentAbstractionsJsonUtilities.DefaultOptions)!;

    /// <summary>放弃还没有交给对话框架的操作。</summary>
    private static void DropUnstarted(AgentConversation conversation)
    {
        foreach (var approval in conversation.Items.OfType<AgentApproval>().Where(item => !item.IsAnswered))
        {
            approval.Status = AgentApprovalStatus.Rejected;
            approval.IsAnswered = true;
        }
    }

    /// <summary>结束正在显示的回复和步骤；没有得到结果的标记为失败。</summary>
    private static void FinishItems(AgentConversation conversation)
    {
        foreach (var reply in conversation.Items.OfType<AgentReply>())
        {
            reply.IsStreaming = false;
        }

        foreach (var group in conversation.Items.OfType<AgentStepGroup>())
        {
            group.IsRunning = false;
        }
    }

    /// <summary>回复中断后，没有得到结果的步骤和操作标记为失败。</summary>
    private static void FailUnfinished(AgentConversation conversation)
    {
        foreach (var step in conversation.Items.OfType<AgentStepGroup>().SelectMany(group => group.Steps).Where(step => step.Status == AgentStepStatus.Running))
        {
            step.Status = AgentStepStatus.Failed;
        }

        foreach (var approval in conversation.Items.OfType<AgentApproval>().Where(item => item is { IsAnswered: true, Status: AgentApprovalStatus.Approved }))
        {
            approval.Status = AgentApprovalStatus.Failed;
            approval.Message = "回复中断，没有得到结果，操作可能已经执行。";
        }
    }

    /// <summary>错误内容中的说明文字。</summary>
    private static string ReadFailure(string text)
    {
        try
        {
            return (string?)JsonNode.Parse(text[AgentTool.FailurePrefix.Length..])?["message"] ?? text;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentOutOfRangeException)
        {
            return text;
        }
    }

    /// <summary>按调用标识查找确认卡片。</summary>
    private static AgentApproval? FindApproval(AgentConversation conversation, string callId)
        => conversation.Items.OfType<AgentApproval>().LastOrDefault(item => item.CallId == callId);

    /// <summary>按调用标识查找步骤。</summary>
    private static AgentStep? FindStep(AgentConversation conversation, string callId)
        => conversation.Items.OfType<AgentStepGroup>().SelectMany(group => group.Steps).LastOrDefault(step => step.CallId == callId);
}
