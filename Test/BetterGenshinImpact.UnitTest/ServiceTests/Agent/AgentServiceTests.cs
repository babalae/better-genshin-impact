using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using Microsoft.Extensions.AI;
using static BetterGenshinImpact.UnitTest.ServiceTests.Agent.ScriptedChatClient;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>检查助手的对话流程：执行、确认、停止、继续、撤销和保存。</summary>
public sealed class AgentServiceTests : IDisposable
{
    /// <summary>测试环境。</summary>
    private readonly AgentTestEnvironment _environment = new();

    /// <summary>被测试的服务。</summary>
    private AgentService Service => _environment.Service;

    /// <summary>模拟的模型。</summary>
    private ScriptedChatClient Client => _environment.Client;

    /// <summary>当前对话中的确认卡片。</summary>
    private AgentApproval[] Approvals => Service.Conversation.Items.OfType<AgentApproval>().ToArray();

    /// <inheritdoc />
    public void Dispose() => _environment.Dispose();

    /// <summary>查看类操作直接执行；发给模型的内容去掉个人信息，显示时换回来。</summary>
    [Fact]
    public async Task View_ShouldRunDirectlyAndHidePersonalInformation()
    {
        Client.Reply(Call("c1", "system_status")).Reply(new TextContent("现在是[账"), new TextContent("户1]，空闲。"));
        await Service.SendAsync($"{AgentTestEnvironment.AccountName}在做什么");

        var step = Assert.Single(Assert.IsType<AgentStepGroup>(Service.Conversation.Items[1]).Steps);
        Assert.Equal(AgentStepStatus.Completed, step.Status);
        Assert.Contains(AgentTestEnvironment.Uid, step.Result);
        Assert.Equal($"现在是{AgentTestEnvironment.AccountName}，空闲。", Assert.IsType<AgentReply>(Service.Conversation.Items[2]).Text);

        var sent = JsonSerializer.Serialize(Client.Requests, AIJsonUtilities.DefaultOptions) + JsonSerializer.Serialize(Service.Conversation.Session);
        Assert.DoesNotContain(AgentTestEnvironment.Uid, sent);
        Assert.DoesNotContain(JsonSerializer.Serialize(AgentTestEnvironment.AccountName).Trim('"'), sent);
        Assert.False(Service.IsBusy);
    }

    /// <summary>启动任务第一次要问，允许后同一对话不再问；重新打开软件后仍能确认。</summary>
    [Fact]
    public async Task Control_ShouldAskOncePerConversationAndSurviveRestart()
    {
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1")));
        await Service.SendAsync("跑每日任务");
        Assert.Empty(_environment.Operations.Calls);

        // 等待确认时重启软件
        var restarted = _environment.CreateService();
        Assert.True(await restarted.OpenAsync(Service.Conversation.Id));
        var approval = Assert.Single(restarted.Conversation.Items.OfType<AgentApproval>());
        Assert.Equal(AgentApprovalStatus.Pending, approval.Status);
        Assert.Equal(new AgentApprovalRow("计划", null, null, "每日任务"), Assert.Single(approval.Rows));

        Client.Reply(new TextContent("已经开始。")).Reply(Call("c2", "runs_start", ("planId", "pln_2"))).Reply(new TextContent("好。"));
        await restarted.DecideAsync(approval, true);
        Assert.Equal(AgentApprovalStatus.Completed, approval.Status);
        Assert.Equal(["start pln_1"], _environment.Operations.Calls);

        await restarted.SendAsync("再跑另一个");
        Assert.Equal(["start pln_1", "start pln_2"], _environment.Operations.Calls);
        Assert.All(restarted.Conversation.Items.OfType<AgentApproval>(), item => Assert.Equal(AgentApprovalStatus.Completed, item.Status));
    }

    /// <summary>删除每次都问；直接回复等于不允许，并把回复交给模型。</summary>
    [Fact]
    public async Task Destructive_ShouldAlwaysAskAndReplyMeansNo()
    {
        Service.Conversation.GrantedCategories.Add(AgentOperationCategory.Destructive);
        Client.Reply(Call("c1", "plans_delete", ("planId", "pln_1"))).Reply(new TextContent("那就不删。"));
        await Service.SendAsync("删掉每日任务");
        await Service.SendAsync("算了，留着");

        Assert.Equal(AgentApprovalStatus.Rejected, Assert.Single(Approvals).Status);
        Assert.Empty(_environment.Operations.Calls);
        Assert.Contains(Client.Requests[^1], message => message.Text.Contains("算了，留着"));
        Assert.Equal("那就不删。", Assert.IsType<AgentReply>(Service.Conversation.Items[^1]).Text);
    }

    /// <summary>一次提出查看和两个要确认的操作时，全部决定后才继续，每个操作按各自的决定处理。</summary>
    [Fact]
    public async Task MixedCalls_ShouldWaitForAllDecisions()
    {
        Client.Reply(Call("c1", "system_status"), Call("c2", "plans_delete", ("planId", "a")), Call("c3", "plans_delete", ("planId", "b")))
            .Reply(new TextContent("完成。"));
        await Service.SendAsync("清理计划");
        Assert.Equal(2, Approvals.Length);

        await Service.DecideAsync(Approvals[0], false);
        Assert.Single(Client.Requests);
        await Service.DecideAsync(Approvals[1], true);
        Assert.Equal(["delete b", "status"], _environment.Operations.Calls.Order());
        Assert.Equal([AgentApprovalStatus.Rejected, AgentApprovalStatus.Completed], Approvals.Select(item => item.Status));
        Assert.IsType<AgentReply>(Service.Conversation.Items[^1]);
    }

    /// <summary>修改设置的卡片显示界面名称和前后的值，执行后可以撤销；之后又被改过时不覆盖。</summary>
    [Fact]
    public async Task Settings_ShouldDescribeChangeAndUndo()
    {
        var pick = _environment.Config.AutoPickConfig;
        var original = pick.Enabled;
        Client.Reply(Call("c1", "settings_update", ("section", "auto_pick"), ("values", new JsonObject { ["enabled"] = !original })))
            .Reply(new TextContent("改好了。"))
            .Reply(Call("c2", "settings_update", ("section", "auto_pick"), ("values", new JsonObject { ["enabled"] = !original })))
            .Reply(new TextContent("又改好了。"));
        await Service.SendAsync("改自动拾取");
        var row = Assert.Single(Approvals[0].Rows);
        Assert.StartsWith("自动拾取", row.Location);
        Assert.NotEqual("enabled", row.Name);
        Assert.Equal([original ? "开" : "关", original ? "关" : "开"], [row.OldValue, row.NewValue]);

        await Service.DecideAsync(Approvals[0], true);
        Assert.Equal(!original, pick.Enabled);
        Assert.True(Approvals[0].CanUndo);
        await Service.UndoAsync(Approvals[0]);
        Assert.Equal(original, pick.Enabled);
        Assert.Equal(AgentApprovalStatus.Undone, Approvals[0].Status);

        // 默认每次都问
        await Service.SendAsync("再改一次");
        await Service.DecideAsync(Approvals[1], true);
        pick.Enabled = original;
        await Service.UndoAsync(Approvals[1]);
        Assert.Equal(AgentApprovalStatus.Completed, Approvals[1].Status);
        Assert.NotNull(Approvals[1].Message);
    }

    /// <summary>参数不正确时把错误交给模型，并在卡片上说明。</summary>
    [Fact]
    public async Task InvalidSetting_ShouldReportFailure()
    {
        Client.Reply(Call("c1", "settings_update", ("section", "auto_pick"), ("values", new JsonObject { ["unknown"] = 1 })))
            .Reply(new TextContent("没有这个设置。"));
        await Service.SendAsync("改不存在的设置");
        await Service.DecideAsync(Assert.Single(Approvals), true);
        Assert.Equal(AgentApprovalStatus.Failed, Approvals[0].Status);
        Assert.Contains("unknown", Approvals[0].Message);
        Assert.False(Approvals[0].CanUndo);
    }

    /// <summary>说到一半停止后，继续时模型能看到之前的内容。</summary>
    [Fact]
    public async Task Stop_ShouldKeepHistoryForNextMessage()
    {
        Client.Reply(ReplyThenWaitAsync).Reply(new TextContent("接着说。"));
        await Service.SendAsync("第一句");
        Assert.True(Assert.IsType<AgentNotice>(Service.Conversation.Items[^1]).CanRetry);

        await Service.SendAsync("第二句");
        Assert.Equal(["第一句", "说到一半", "第二句"], Client.Requests[^1].Where(message => message.Role != ChatRole.System).Select(message => message.Text));
        Assert.Equal("接着说。", Assert.IsType<AgentReply>(Service.Conversation.Items[^1]).Text);
        return;

        async IAsyncEnumerable<AIContent> ReplyThenWaitAsync([EnumeratorCancellation] CancellationToken ct)
        {
            yield return new TextContent("说到一半");
            Service.Stop();
            await Task.Delay(Timeout.Infinite, ct);
        }
    }

    /// <summary>执行操作时停止，再继续时不会重复执行已经允许的操作。</summary>
    [Fact]
    public async Task StopDuringTool_ShouldNotRepeatApprovedOperation()
    {
        _environment.Operations.OnStatus = async ct =>
        {
            Service.Stop();
            await Task.Delay(Timeout.Infinite, ct);
        };
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1"))).Reply(Call("c2", "system_status")).Reply(new TextContent("继续完成。"));
        await Service.SendAsync("跑每日任务");
        await Service.DecideAsync(Assert.Single(Approvals), true);
        Assert.Equal(AgentStepStatus.Failed, Service.Conversation.Items.OfType<AgentStepGroup>().Single().Steps[0].Status);

        await Service.RetryAsync();
        Assert.Equal(["start pln_1", "status"], _environment.Operations.Calls);
        Assert.Equal("继续完成。", Assert.IsType<AgentReply>(Service.Conversation.Items[^1]).Text);
    }

    /// <summary>连接失败后可以重试，用户的话不会丢。</summary>
    [Fact]
    public async Task Failure_ShouldAllowRetry()
    {
        Client.Reply(_ => throw new HttpRequestException("网络断开")).Reply(new TextContent("恢复了。"));
        await Service.SendAsync("你好");
        Assert.True(Assert.IsType<AgentNotice>(Service.Conversation.Items[^1]) is { IsError: true, CanRetry: true });

        await Service.RetryAsync();
        Assert.Contains(Client.Requests[^1], message => message.Text == "你好");
        Assert.Equal("恢复了。", Assert.IsType<AgentReply>(Service.Conversation.Items[^1]).Text);
    }

    /// <summary>对话保存后可以列出、打开和继续，模型仍能看到之前的内容。</summary>
    [Fact]
    public async Task Conversation_ShouldRestore()
    {
        Client.Reply(Call("c1", "system_status")).Reply(new TextContent("空闲。")).Reply(new TextContent("还是空闲。"));
        await Service.SendAsync("状态");
        var id = Service.Conversation.Id;

        var restarted = _environment.CreateService();
        var summary = Assert.Single(await restarted.ListAsync());
        Assert.Equal((id, "状态"), (summary.Id, summary.Title));
        Assert.True(await restarted.OpenAsync(id));
        Assert.Equal(3, restarted.Conversation.Items.Count);
        await restarted.SendAsync("现在呢");
        Assert.Contains(Client.Requests[^1], message => message.Text == "空闲。");

        restarted.Delete(id);
        Assert.Empty(await restarted.ListAsync());
        Assert.Empty(restarted.Conversation.Items);
    }
}
