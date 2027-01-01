using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>计划在编辑会话之外（AI 助手、对外接口）被修改后，已打开的文档随之更新。</summary>
public sealed class PuloniaPlanSynchronizationTests : IDisposable
{
    /// <summary>本测试独占的目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-plan-sync-" + Guid.NewGuid().ToString("N"));

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>外部修改直接显示并保留选中的任务；有未保存的修改时不覆盖；新建和删除同步到列表。</summary>
    [Fact]
    public async Task ExternalChanges_ShouldUpdateDocuments()
    {
        // 1. 会话加载已有的计划，选中其中的任务
        using var store = new PuloniaTaskStore(_directory);
        var plan = new PuloniaTaskPlan
        {
            Name = "每日任务",
            RootTask = new PuloniaTask { Name = "每日任务", Children = [new PuloniaTask { Name = "自动秘境" }, new PuloniaTask { Name = "领取奖励" }] }
        };
        await store.SavePlanAsync(plan);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        await using var tasks = new PuloniaTaskService(store, new PuloniaTaskBuilder(store), [], new PuloniaGameTaskCoordinator(null!),
            new TaskStopService(NullLogger<TaskStopService>.Instance), accountService: accounts);
        var session = new PuloniaPlanEditingSession(store, new PuloniaTaskClipboardService(), tasks, new PuloniaTaskResourceCatalog(), accounts);
        await session.InitializeAsync();
        var document = Assert.Single(session.Documents);
        document.SelectedNode = document.RootNode.Children[1];
        var selectedId = document.SelectedNode.Id;

        // 2. 在别处改名
        await ChangeAsync(saved => saved.Description = "助手写的说明");
        Assert.Equal(("助手写的说明", selectedId, false), (document.Description, document.SelectedNode?.Id, document.IsDirty));

        // 3. 有未保存的修改时保留用户正在编辑的内容
        document.Description = "用户正在写";
        await ChangeAsync(saved => saved.Description = "助手又改了");
        Assert.Equal("用户正在写", document.Description);

        // 4. 新建和删除
        var other = new PuloniaTaskPlan { Name = "助手新建", RootTask = new PuloniaTask { Name = "助手新建" } };
        await store.SavePlanAsync(other);
        await session.SynchronizePlansAsync();
        Assert.Equal(["每日任务", "助手新建"], session.Documents.Select(item => item.Name));
        await store.DeletePlanAsync(other.Id, (await store.LoadPlanAsync(other.Id))!.Revision);
        await session.SynchronizePlansAsync();
        Assert.Same(document, Assert.Single(session.Documents));
        return;

        async Task ChangeAsync(Action<PuloniaTaskPlan> change)
        {
            var saved = (await store.LoadPlanAsync(plan.Id))!;
            change(saved);
            await store.SavePlanAsync(saved);
            await session.SynchronizePlansAsync();
        }
    }
}
