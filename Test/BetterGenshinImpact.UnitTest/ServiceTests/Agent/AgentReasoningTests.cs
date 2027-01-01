using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Service.Agent.Model;
using Microsoft.Extensions.AI;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>
/// 用真实的 OpenAI 客户端连接本机模拟服务，检查思考内容是否原样传回。模拟服务与 DeepSeek 的思考模式一样，缺少 reasoning_content 时返回 400。
/// </summary>
public sealed class AgentReasoningTests
{
    /// <summary>直接执行的调用、经确认执行或拒绝的调用，以及之后的对话，都要带上当时的思考内容。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reasoning_ShouldBeSentBack(bool isAllowed)
    {
        using var server = new ThinkingServer(
            Reply("想一", Call(0, "c1", "system_status")),
            Reply("想二", Call(0, "c2", "system_status"), Call(1, "c3", "plans_delete", "a"), Call(2, "c4", "plans_delete", "b")),
            Reply("想三", new JsonObject { ["content"] = "完成。" }),
            Reply("想四", new JsonObject { ["content"] = "不客气。" }));
        using var environment = new AgentTestEnvironment();
        var service = environment.CreateService(_ => new LlmConnection(LlmApi.OpenAi, server.Endpoint, "key", "test").CreateClient());

        await service.SendAsync("清理计划");
        Assert.Empty(service.Conversation.Items.OfType<AgentNotice>().Select(notice => notice.Text));
        var approvals = service.Conversation.Items.OfType<AgentApproval>().ToArray();
        Assert.Equal(2, approvals.Length);
        await service.DecideAsync(approvals[0], isAllowed);
        await service.DecideAsync(approvals[1], true);
        await service.SendAsync("谢谢");

        Assert.Empty(service.Conversation.Items.OfType<AgentNotice>().Select(notice => notice.Text));
        Assert.Equal(["完成。", "不客气。"], service.Conversation.Items.OfType<AgentReply>().Select(reply => reply.Text));
        Assert.Equal(["想一", "想二", "想三"], server.LastReasoning);
        Assert.Equal(isAllowed ? 2 : 1, environment.Operations.Calls.Count(call => call.StartsWith("delete", StringComparison.Ordinal)));
    }

    /// <summary>对话中途换模型：去掉原来模型的思考内容；新模型也要求思考内容时，之前的每条消息都补上占位文字。</summary>
    [Fact]
    public async Task SwitchedModel_ShouldNotReceiveOldReasoning()
    {
        using var first = new ThinkingServer(Reply("想一", Call(0, "c1", "system_status")), Reply("想二", new JsonObject { ["content"] = "没有任务。" }));
        using var second = new ThinkingServer(Reply("想三", new JsonObject { ["content"] = "不客气。" }), Reply("想四", new JsonObject { ["content"] = "再见。" }));
        using var environment = new AgentTestEnvironment();
        var other = environment.AddModel(new LlmModel { Name = "other", ReturnsReasoning = true });
        var service = environment.CreateService(connection => (connection with
        {
            Endpoint = connection.Model == other.Model ? second.Endpoint : first.Endpoint
        }).CreateClient());

        await service.SendAsync("在运行什么");
        environment.Config.AgentConfig.SelectedModel = other;
        await service.SendAsync("谢谢");
        Assert.Equal([" ", " "], second.LastReasoning);
        await service.SendAsync("再见");
        Assert.Equal([" ", " ", "想三"], second.LastReasoning);
        Assert.Equal(["没有任务。", "不客气。", "再见。"], service.Conversation.Items.OfType<AgentReply>().Select(reply => reply.Text));
    }

    /// <summary>换成 Claude 时，其他服务的调用编号含有它不接受的字符；改写后调用和结果仍然对应。</summary>
    [Fact]
    public async Task ToolCallIds_ShouldBeAcceptedByAnthropic()
    {
        using var client = new ScriptedChatClient().Reply(new TextContent("好。"));
        ChatMessage[] messages =
        [
            new(ChatRole.Assistant, [new FunctionCallContent("functions.get_time:0", "get_time")]),
            new(ChatRole.Tool, [new FunctionResultContent("functions.get_time:0", "12:00")])
        ];
        await new ToolCallIdChatClient(client).GetStreamingResponseAsync(messages).ToChatResponseAsync();

        var contents = client.Requests[^1].SelectMany(message => message.Contents).ToArray();
        Assert.Equal("functions_get_time_0", contents.OfType<FunctionCallContent>().Single().CallId);
        Assert.Equal("functions_get_time_0", contents.OfType<FunctionResultContent>().Single().CallId);
    }

    /// <summary>一次回复：先是思考内容，然后是文字或调用。</summary>
    private static JsonObject[] Reply(string reasoning, params JsonObject[] deltas)
        => [new JsonObject { ["role"] = "assistant", ["reasoning_content"] = reasoning }, .. deltas];

    /// <summary>一次工具调用。</summary>
    private static JsonObject Call(int index, string id, string name, string? planId = null) => new()
    {
        ["tool_calls"] = new JsonArray(new JsonObject
        {
            ["index"] = index,
            ["id"] = id,
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["arguments"] = planId is null ? "{}" : new JsonObject { ["planId"] = planId }.ToJsonString()
            }
        })
    };

    /// <summary>按预先写好的内容逐次回复，并检查记录中每条助手消息都有思考内容的服务。</summary>
    private sealed class ThinkingServer : IDisposable
    {
        /// <summary>监听本机端口。</summary>
        private readonly HttpListener _listener = new();

        /// <summary>还没有使用的回复。</summary>
        private readonly Queue<JsonObject[]> _replies;

        /// <summary>服务地址。</summary>
        public string Endpoint { get; }

        /// <summary>最近一次请求中各条助手消息的思考内容。</summary>
        public string?[] LastReasoning { get; private set; } = [];

        public ThinkingServer(params JsonObject[][] replies)
        {
            _replies = new Queue<JsonObject[]>(replies);

            // 取一个空闲端口
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var address = $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/";
            socket.Stop();

            Endpoint = address + "v1";
            _listener.Prefixes.Add(address);
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        /// <summary>逐个处理请求，直到停止监听。</summary>
        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                var request = await JsonNode.ParseAsync(context.Request.InputStream);
                LastReasoning = request!["messages"]!.AsArray().Where(message => (string?)message!["role"] == "assistant")
                    .Select(message => (string?)message!["reasoning_content"]).ToArray();
                string body;
                if (LastReasoning.Any(string.IsNullOrEmpty))
                {
                    context.Response.StatusCode = 400;
                    context.Response.ContentType = "application/json";
                    body = """{"error":{"message":"The `reasoning_content` in the thinking mode must be passed back to the API.","type":"invalid_request_error"}}""";
                }
                else
                {
                    context.Response.ContentType = "text/event-stream";
                    body = string.Concat(_replies.Dequeue().Select(delta => $"data: {CreateChunk(delta).ToJsonString()}\n\n")) + "data: [DONE]\n\n";
                }

                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
                context.Response.Close();
            }
        }

        /// <summary>流式回复中的一段。</summary>
        private static JsonObject CreateChunk(JsonObject delta) => new()
        {
            ["id"] = "reply",
            ["object"] = "chat.completion.chunk",
            ["created"] = 1,
            ["model"] = "test",
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta })
        };

        /// <inheritdoc />
        public void Dispose() => _listener.Close();
    }
}
