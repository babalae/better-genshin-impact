using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.ExternalAccess.Core;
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
        Client.Reply(Call("c1", "system_status")).Reply(new TextContent("现在是[账"), new TextContent("号1]，空闲。"));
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

    /// <summary>截图第一次要问；图片附在全部结果之后发给模型，界面显示同一张。图片保存在对话目录中，重新打开后仍能看到，删除对话时一起删除。</summary>
    [Fact]
    public async Task Screenshot_ShouldBeSentToModelAndSaved()
    {
        _environment.Model.SupportsImages = true;
        Client.Reply(Call("c1", "runtime_screenshot"), Call("c2", "system_status")).Reply(new TextContent("在大世界。")).Reply(new TextContent("左上角是小地图。"));
        await Service.SendAsync("看看现在的画面");
        Assert.Empty(_environment.Operations.Calls);
        await Service.DecideAsync(Assert.Single(Approvals), true);

        // 后续的话仍能看到之前的画面
        await Service.SendAsync("左上角是什么");
        Assert.All(Client.Requests.Skip(1), request => Assert.Equal(ReadImage(Approvals[0]), Assert.Single(FindImages(request)).Data.ToArray()));
        Assert.Equal("image/jpeg", FindImages(Client.Requests[^1])[0].MediaType);
        Assert.Equal(AgentApprovalStatus.Completed, Approvals[0].Status);
        // 重新打开软件后，界面和模型仍能看到
        Client.Reply(new TextContent("右上角是任务。"));
        var restarted = _environment.CreateService();
        Assert.True(await restarted.OpenAsync(Service.Conversation.Id));
        Assert.Equal(Approvals[0].Image, Assert.Single(restarted.Conversation.Items.OfType<AgentApproval>()).Image);
        await restarted.SendAsync("右上角呢");
        Assert.Single(FindImages(Client.Requests[^1]));

        // 图片已经不在时，对话仍能继续
        var path = Approvals[0].Image!.Path;
        File.Delete(path);
        Client.Reply(new TextContent("需要重新截取。"));
        await restarted.SendAsync("左下角呢");
        Assert.Empty(FindImages(Client.Requests[^1]));

        restarted.Delete(restarted.Conversation.Id);
        Assert.False(Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(path))));
    }

    /// <summary>用户发送的图片附在说的话后面，不受截取画面的数量限制，重新打开后仍然有；换成不能看图的模型时只发送说明。</summary>
    [Fact]
    public async Task UserImages_ShouldBeSentAndSaved()
    {
        _environment.Model.SupportsImages = true;
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        for (var i = 1; i <= 4; i++)
        {
            Client.Reply(Call("c" + i, "runtime_screenshot"));
        }

        Client.Reply(new TextContent("找到了。"));
        await Service.SendAsync("找到这两个地方", new ExternalImage([1, 1], "image/jpeg"), new ExternalImage([2, 2], "image/png"));
        foreach (var request in Client.Requests)
        {
            var contents = Assert.Single(request, message => message.Text.StartsWith("找到这两个地方", StringComparison.Ordinal)).Contents;
            Assert.Equal([new byte[] { 1, 1 }, [2, 2]], contents.OfType<DataContent>().Select(image => image.Data.ToArray()));
            Assert.Equal(["image/jpeg", "image/png"], contents.OfType<DataContent>().Select(image => image.MediaType));
        }

        Assert.Equal(2 + 3, FindImages(Client.Requests[^1]).Length);
        Assert.Equal(2 + 4, Service.Conversation.Images.Count());

        // 重新打开后只发送图片
        Client.Reply(new TextContent("又一张。"));
        var restarted = _environment.CreateService();
        Assert.True(await restarted.OpenAsync(Service.Conversation.Id));
        Assert.Equal(Service.Conversation.Images, restarted.Conversation.Images);
        await restarted.SendAsync(string.Empty, new ExternalImage([3, 3], "image/jpeg"));
        Assert.Equal(3 + 3, FindImages(Client.Requests[^1]).Length);

        _environment.Model.SupportsImages = false;
        Client.Reply(new TextContent("看不到。"));
        await restarted.SendAsync("这是什么");
        Assert.Empty(FindImages(Client.Requests[^1]));
        Assert.Contains(Client.Requests[^1], message => message.Text.Contains(restarted.Conversation.Images.Last().Name));
    }

    /// <summary>截图允许过之后不再询问，只显示成一行。</summary>
    [Fact]
    public async Task GrantedScreenshot_ShouldBeCompact()
    {
        _environment.Model.SupportsImages = true;
        Client.Reply(Call("c1", "runtime_screenshot")).Reply(Call("c2", "runtime_screenshot")).Reply(new TextContent("看完了。"));
        await Service.SendAsync("看两次");
        await Service.DecideAsync(Assert.Single(Approvals), true);
        Assert.Equal([false, true], Approvals.Select(approval => approval.IsCompact));
        Assert.All(Approvals, approval => Assert.Equal(AgentApprovalStatus.Completed, approval.Status));
    }

    /// <summary>自动模式下直接执行并显示卡片，设置修改仍能撤销；删除仍要问。</summary>
    [Fact]
    public async Task Auto_ShouldRunDirectlyButAskBeforeDestructive()
    {
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        var pick = _environment.Config.AutoPickConfig;
        var original = pick.Enabled;
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1")),
                Call("c2", "settings_update", ("section", "auto_pick"), ("values", new JsonObject { ["enabled"] = !original })))
            .Reply(Call("c3", "plans_delete", ("planId", "pln_1")));
        await Service.SendAsync("跑一次，关掉拾取，再删掉计划");

        Assert.Equal(["start pln_1"], _environment.Operations.Calls);
        Assert.Equal(!original, pick.Enabled);
        Assert.Equal([AgentApprovalStatus.Completed, AgentApprovalStatus.Completed, AgentApprovalStatus.Pending], Approvals.Select(item => item.Status));
        Assert.False(Approvals[2].OffersAuto);

        await Service.UndoAsync(Approvals[1]);
        Assert.Equal((original, AgentApprovalStatus.Undone), (pick.Enabled, Approvals[1].Status));
    }

    /// <summary>自动模式下，用户在设置中选择要问的类别仍先问。</summary>
    [Fact]
    public async Task Auto_ShouldFollowSettings()
    {
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        _environment.Config.AgentConfig.AutoControlApproval = AgentApprovalMode.Always;
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1")));
        await Service.SendAsync("跑每日任务");
        Assert.Equal((AgentApprovalStatus.Pending, false), (Approvals[0].Status, Approvals[0].GrantsConversation));
        Assert.Empty(_environment.Operations.Calls);
    }

    /// <summary>选择“以后不再问”后，自动模式不用问的立即执行，其余继续等待；之后的对话也使用自动模式。</summary>
    [Fact]
    public async Task SwitchingToAuto_ShouldReleasePendingOperations()
    {
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1")), Call("c2", "plans_delete", ("planId", "pln_2"))).Reply(new TextContent("完成。"));
        await Service.SendAsync("跑一个，删一个");
        Assert.Equal([true, false], Approvals.Select(item => item.OffersAuto));

        await Service.SetModeAsync(AgentPermissionMode.Auto);
        Assert.Equal([AgentApprovalStatus.Approved, AgentApprovalStatus.Pending], Approvals.Select(item => item.Status));
        await Service.DecideAsync(Approvals[1], false);
        Assert.Equal(["start pln_1"], _environment.Operations.Calls);

        Service.StartNew();
        Assert.Equal(AgentPermissionMode.Auto, Service.Mode);
    }

    /// <summary>完全放行时删除也直接执行，只对当前对话有效，重新打开后也不保留。</summary>
    [Fact]
    public async Task Unrestricted_ShouldOnlyAffectCurrentConversation()
    {
        await Service.SetModeAsync(AgentPermissionMode.Unrestricted);
        Client.Reply(Call("c1", "plans_delete", ("planId", "pln_1"))).Reply(new TextContent("删掉了。"));
        await Service.SendAsync("删掉每日任务");
        Assert.Equal(["delete pln_1"], _environment.Operations.Calls);

        var id = Service.Conversation.Id;
        Service.StartNew();
        Assert.Equal(AgentPermissionMode.Confirm, Service.Mode);
        Assert.True(await Service.OpenAsync(id));
        Assert.Equal(AgentPermissionMode.Confirm, Service.Mode);
    }

    /// <summary>回复途中换成更严格的模式，之后提出的操作立即按新的模式判断。</summary>
    [Fact]
    public async Task SwitchingWhileReplying_ShouldAffectNextOperation()
    {
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        _environment.Operations.OnStatus = _ => Service.SetModeAsync(AgentPermissionMode.Confirm);
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1"))).Reply(Call("c2", "system_status")).Reply(Call("c3", "runs_start", ("planId", "pln_2")));
        await Service.SendAsync("跑两个");
        Assert.Equal(["start pln_1", "status"], _environment.Operations.Calls);
        Assert.Equal([AgentApprovalStatus.Completed, AgentApprovalStatus.Pending], Approvals.Select(item => item.Status));
    }

    /// <summary>修改战斗队伍后可以撤销；之后又被改过时不覆盖。</summary>
    [Fact]
    public async Task CombatTeams_ShouldUndo()
    {
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        var original = await _environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId);
        var name = original.Teams[0].Name;
        await RenameAsync("c1", "新名字");
        Assert.Equal("新名字", (await _environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId)).Teams[0].Name);
        Assert.True(Approvals[0].CanUndo);
        await Service.UndoAsync(Approvals[0]);
        Assert.Equal(AgentApprovalStatus.Undone, Approvals[0].Status);
        Assert.Equal(name, (await _environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId)).Teams[0].Name);

        await RenameAsync("c2", "新名字");
        var edited = await _environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId);
        edited.Teams[0].Name = "用户改的名字";
        await _environment.TaskStore.SaveCombatTeamsAsync(edited, accountId: AgentTestEnvironment.AccountId);
        await Service.UndoAsync(Approvals[1]);
        Assert.NotNull(Approvals[1].Message);
        Assert.Equal("用户改的名字", (await _environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId)).Teams[0].Name);
        return;

        async Task RenameAsync(string callId, string newName)
        {
            var teams = await _environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId);
            teams.Teams[0].Name = newName;
            Client.Reply(Call(callId, "combat_teams_update", ("document", JsonNode.Parse(PuloniaTaskJson.Write(teams))))).Reply(new TextContent("改好了。"));
            await Service.SendAsync("改队伍名称");
        }
    }

    /// <summary>生成卡片后切换了窗口中的账号，执行和撤销仍针对卡片上写明的账号。</summary>
    [Fact]
    public async Task Approval_ShouldKeepAccount()
    {
        using var environment = new AgentTestEnvironment(hasOtherAccount: true);
        var teams = await environment.TaskStore.LoadCombatTeamsAsync(accountId: AgentTestEnvironment.AccountId);
        var name = teams.Teams[0].Name;
        teams.Teams[0].Name = "新名字";
        environment.Client.Reply(Call("c1", "combat_teams_update", ("document", JsonNode.Parse(PuloniaTaskJson.Write(teams)))))
            .Reply(new TextContent("改好了。"));
        await environment.Service.SendAsync("改队伍名称");
        var approval = Assert.Single(environment.Service.Conversation.Items.OfType<AgentApproval>());
        Assert.Contains(approval.Rows, row => row is { Name: "账号", NewValue: AgentTestEnvironment.AccountName });

        environment.CurrentAccountId = AgentTestEnvironment.OtherId;
        await environment.Service.DecideAsync(approval, true);
        Assert.Equal(("新名字", name), (await ReadNameAsync(AgentTestEnvironment.AccountId), await ReadNameAsync(AgentTestEnvironment.OtherId)));
        await environment.Service.UndoAsync(approval);
        Assert.Equal(name, await ReadNameAsync(AgentTestEnvironment.AccountId));
        return;

        async Task<string> ReadNameAsync(string accountId) => (await environment.TaskStore.LoadCombatTeamsAsync(accountId: accountId)).Teams[0].Name;
    }

    /// <summary>撤销任务计划时恢复全部内容，包括助手不能写入的 Shell 任务。</summary>
    [Fact]
    public async Task Plan_ShouldRestoreShellTask()
    {
        var store = _environment.TaskStore;
        var plan = await store.SavePlanAsync(new PuloniaTaskPlan
        {
            Name = "每日任务",
            RootTask = new PuloniaTask { Name = "根", Children = [new PuloniaTask { Name = "命令", TaskType = "shell", Path = "script" }] }
        });
        var undo = _environment.CreateUndo();
        var backup = await undo.BackupAsync("plans.update", new JsonObject { ["planId"] = plan.Id }, CancellationToken.None);

        var changed = PuloniaTaskJson.ClonePlan(plan);
        changed.RootTask.Children.Clear();
        await store.SavePlanAsync(changed);
        backup = await undo.CompleteAsync("plans.update", backup!);
        Assert.True(await undo.RestoreAsync("plans.update", backup!));
        Assert.Equal("命令", Assert.Single((await store.LoadPlanAsync(plan.Id))!.RootTask.Children).Name);

        // 已经撤销过，内容与修改后不同，不再写回
        Assert.False(await undo.RestoreAsync("plans.update", backup!));
    }

    /// <summary>截图很多时只发送最近几张。</summary>
    [Fact]
    public async Task Screenshots_ShouldSendOnlyRecent()
    {
        _environment.Model.SupportsImages = true;
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        for (var i = 1; i <= 5; i++)
        {
            Client.Reply(Call("c" + i, "runtime_screenshot"));
        }

        Client.Reply(new TextContent("看完了。"));
        await Service.SendAsync("看五次");
        Assert.Equal(5, Approvals.Length);
        Assert.All(Approvals, approval => Assert.True(approval.IsCompact));
        Assert.Equal(Approvals.TakeLast(3).Select(ReadImage), FindImages(Client.Requests[^1]).Select(image => image.Data.ToArray()));
    }

    /// <summary>模型不能看图时不提供截图。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Screenshot_ShouldRequireImageSupport(bool supportsImages)
    {
        _environment.Model.SupportsImages = supportsImages;
        Client.Reply(new TextContent("你好。"));
        await Service.SendAsync("你好");
        Assert.Equal(supportsImages, Client.Options!.Tools!.Any(tool => tool.Name == "runtime_screenshot"));
        Assert.Equal(supportsImages, Client.Options.Instructions!.Contains("runtime_screenshot"));
    }

    /// <summary>一次请求中附上的图片。</summary>
    private static DataContent[] FindImages(IEnumerable<ChatMessage> messages)
        => messages.SelectMany(message => message.Contents).OfType<DataContent>().ToArray();

    /// <summary>卡片上显示的图片的内容。</summary>
    private static byte[] ReadImage(AgentApproval approval) => File.ReadAllBytes(approval.Image!.Path);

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

    /// <summary>不用问的操作在等同一次提出的其他操作确认时还没有执行，此时说了新的话，它也不再执行。</summary>
    [Fact]
    public async Task Reply_ShouldRejectEverythingNotStarted()
    {
        _environment.Config.AgentConfig.Mode = AgentPermissionMode.Auto;
        Client.Reply(Call("c1", "runs_start", ("planId", "pln_1")), Call("c2", "plans_delete", ("planId", "pln_1"))).Reply(new TextContent("都取消了。"));
        await Service.SendAsync("跑一次，再删掉计划");
        Assert.Equal([AgentApprovalStatus.Approved, AgentApprovalStatus.Pending], Approvals.Select(item => item.Status));

        await Service.SendAsync("都不要做了");
        Assert.Equal([AgentApprovalStatus.Rejected, AgentApprovalStatus.Rejected], Approvals.Select(item => item.Status));
        Assert.Empty(_environment.Operations.Calls);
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

        // 逐项确认时每次都问
        await Service.SendAsync("再改一次");
        await Service.DecideAsync(Approvals[1], true);
        pick.Enabled = original;
        await Service.UndoAsync(Approvals[1]);
        Assert.Equal(AgentApprovalStatus.Completed, Approvals[1].Status);
        Assert.NotNull(Approvals[1].Message);
    }

    /// <summary>等待确认期间用户自己改过设置，撤销后回到用户改的值，而不是提出时的值。</summary>
    [Fact]
    public async Task Undo_ShouldRestoreValueBeforeExecution()
    {
        var pick = _environment.Config.AutoPickConfig;
        Client.Reply(Call("c1", "settings_update", ("section", "auto_pick"), ("values", new JsonObject { ["itemTextLeftOffset"] = 120 })))
            .Reply(new TextContent("改好了。"));
        await Service.SendAsync("改识别范围");
        pick.ItemTextLeftOffset = 118;
        await Service.DecideAsync(Assert.Single(Approvals), true);
        Assert.Equal(120, pick.ItemTextLeftOffset);

        await Service.UndoAsync(Approvals[0]);
        Assert.Equal((118, AgentApprovalStatus.Undone), (pick.ItemTextLeftOffset, Approvals[0].Status));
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

    /// <summary>回复途中可以插话：停下当前回复，按新的话继续，不显示“已停止”；连续插话合并成一次回复。</summary>
    [Fact]
    public Task Interjection_ShouldInterruptReply() => RunOnUiThread(async () =>
    {
        var started = new TaskCompletionSource();
        Client.Reply(ReplyThenWaitAsync).Reply(new TextContent("改跑秘境。"));
        var first = Service.SendAsync("跑每日任务");
        await started.Task;
        await Task.WhenAll(Service.SendAsync("算了"), Service.SendAsync("改跑秘境"), first);

        Assert.Equal(["跑每日任务", "好的，", "算了", "改跑秘境"],
            Client.Requests[^1].Where(message => message.Role != ChatRole.System).Select(message => message.Text));
        Assert.Equal(2, Client.Requests.Count);
        Assert.Empty(Service.Conversation.Items.OfType<AgentNotice>());
        Assert.Equal("改跑秘境。", Assert.IsType<AgentReply>(Service.Conversation.Items[^1]).Text);
        return;

        async IAsyncEnumerable<AIContent> ReplyThenWaitAsync([EnumeratorCancellation] CancellationToken ct)
        {
            yield return new TextContent("好的，");
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
    });

    /// <summary>服务要求在界面线程使用；同时发送几句话的用例需要真正的单线程环境。</summary>
    private static async Task RunOnUiThread(Func<Task> action)
    {
        var thread = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            thread.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true }.Start();
        var dispatcher = await thread.Task;
        try
        {
            await await dispatcher.InvokeAsync(action);
        }
        finally
        {
            dispatcher.InvokeShutdown();
        }
    }

    /// <summary>启动运行后显示卡片，由程序更新到结束，不再请求模型。</summary>
    [Theory]
    [InlineData("quickRun.start", "{\"runId\":\"run_1\"}", 1, false)]
    [InlineData("soloRuns.start", "{\"runId\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"taskName\":\"自动秘境\"}", 1, true)]
    [InlineData("runs.start", "{\"runs\":[{\"accountId\":\"a\",\"runId\":\"run_1\"},{\"accountId\":\"b\",\"runId\":\"run_2\"}]}", 2, false)]
    [InlineData("settings.update", "{\"runId\":\"run_1\"}", 0, false)]
    public void StartedRuns_ShouldBeRecognized(string operationId, string result, int count, bool isSolo)
    {
        var approval = new AgentApproval { CallId = "c1", OperationId = operationId, Category = AgentOperationCategory.Control, Title = "运行", AccountId = "a" };
        var runs = AgentRunTracker.ReadRuns(approval, result);
        Assert.Equal(count, runs.Count);
        Assert.All(runs, run => Assert.Equal(isSolo, run.IsSolo));
        Assert.Equal(new[] { "a", "b" }.Take(count), runs.Select(run => run.AccountId));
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

    /// <summary>清理全部对话后，正在显示的也不在了；清理前开始的工作结束后再保存，对话不会重新出现。</summary>
    [Fact]
    public async Task Clear_ShouldNotBringConversationBack()
    {
        Client.Reply(new TextContent("你好。")).Reply(new TextContent("新的对话。"));
        await Service.SendAsync("第一个对话");
        var cleared = Service.Conversation;

        await Service.ClearAsync(CancellationToken.None);
        _environment.Store.Save(cleared);
        Assert.Empty(Service.Conversation.Items);
        Assert.Empty(await Service.ListAsync());

        await Service.SendAsync("第二个对话");
        Assert.Equal("第二个对话", Assert.Single(await Service.ListAsync()).Title);
    }
}
