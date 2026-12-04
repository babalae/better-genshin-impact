using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.GameTask.TaskProgress;
using BetterGenshinImpact.ViewModel.Pages;
using Newtonsoft.Json;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

public class ScriptGroupRunQueueTests
{
    private static ScriptGroup Group(string name) => new()
    {
        Name = name,
        Projects = [new() { Name = "one" }, new() { Name = "two" }]
    };

    [Fact]
    public void EditingDuringRunChangesTheNextGroupAndLaterLaps()
    {
        var a = Group("A");
        List<string> saved = [];
        var queue = new ScriptGroupRunQueue([a, Group("B"), Group("C")], 0, names => saved = names);
        var current = queue.TakeNext()!;
        queue.Remove(current);
        queue.Remove(queue.Items[1]);
        queue.Append(a);
        Assert.Equal(new[] { "A", "C", "A" }, saved);
        Assert.Equal(ScriptGroupQueueState.Running, current.State);
        Assert.Equal("C", queue.TakeNext()!.Name);
        Assert.Equal("A", queue.TakeNext()!.Name);
        Assert.Null(queue.TakeNext());

        queue.StartNextLap();
        Assert.All(queue.Items, item => Assert.True(item.IsPending));
        Assert.Equal("A", queue.TakeNext()!.Name);
    }

    [Fact]
    public void StopIsVisibleAfterThePreviousGroupReleasedItsToken()
    {
        var cancellation = new CancellationContext();
        cancellation.Set();
        var startedAt = cancellation.ManualStopVersion;
        cancellation.Clear();
        cancellation.ManualCancel();
        Assert.NotEqual(startedAt, cancellation.ManualStopVersion);
    }

    [Fact]
    public void SaveFailureLeavesPendingItemsIntact()
    {
        var queue = new ScriptGroupRunQueue([Group("A"), Group("B")], 0, _ => throw new IOException());
        queue.TakeNext();
        Assert.Throws<IOException>(() => queue.Remove(queue.Items[1]));
        Assert.Throws<IOException>(() => queue.Append(Group("C")));
        Assert.Equal(new[] { "A", "B" }, queue.Items.Select(g => g.Name));
    }

    [Fact]
    public void ExplicitStartCanSelectARepeatedGroup()
    {
        var a = Group("A");
        var queue = new ScriptGroupRunQueue([a, Group("B"), a], 2, _ => { });
        Assert.Equal(ScriptGroupQueueState.BeforeStart, queue.Items[0].State);
        Assert.Same(queue.Items[2], queue.TakeNext());
        Assert.Null(queue.TakeNext());
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(2, 2)]
    public void AutoResumeUsesLegacyCheckpointOrSavedOccurrence(int? occurrence, int expectedIndex)
    {
        var a = Group("A");
        var progress = new TaskProgress
        {
            ScriptGroupNames = ["A", "B", "A"], QueueGroupIndex = occurrence, LastScriptGroupName = "A",
            LastSuccessScriptGroupProjectInfo = new() { Name = "one" }
        };
        TaskProgressManager.GenerNextProjectInfo(progress, [a, Group("B"), a]);
        Assert.Equal(expectedIndex, progress.Next!.GroupIndex);
        Assert.Equal(1, progress.Next.Index);
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(1, true, 0)]
    [InlineData(1, false, null)]
    public void StopBetweenGroupsResumesAtBoundary(int finished, bool loop, int? expected)
    {
        var progress = new TaskProgress
        {
            ScriptGroupNames = ["A", "C"], QueueGroupIndex = finished, QueueGroupFinished = true, Loop = loop
        };
        TaskProgressManager.GenerNextProjectInfo(progress, [Group("A"), Group("C")]);
        Assert.Equal(expected, progress.Next?.GroupIndex);
    }

    [Fact]
    public void MissingSavedGroupResumesAtItsSurvivingSuccessor()
    {
        var progress = new TaskProgress { ScriptGroupNames = ["A", "B", "C"], QueueGroupIndex = 1 };
        TaskProgressManager.GenerNextProjectInfo(progress, [Group("A"), Group("C")]);
        Assert.Equal("C", progress.Next!.GroupName);
        Assert.Equal(1, progress.Next.GroupIndex);
    }

    [Fact]
    public void EditingAndSavingProjectProgressPreservesBothOnDisk()
    {
        var progress = new TaskProgress
        {
            Name = Guid.NewGuid().ToString("N"), ScriptGroupNames = ["A", "B"], QueueGroupIndex = 0
        };
        var path = Global.Absolute(Path.Combine("log", "task_progress", progress.Name + ".json"));
        try
        {
            TaskProgressManager.SaveTaskProgress(progress);
            Parallel.Invoke(
                () => TaskProgressManager.SaveQueueOrder(progress, ["A", "C"]),
                () =>
                {
                    progress.LastScriptGroupName = "A";
                    progress.LastSuccessScriptGroupProjectInfo = new() { Name = "one" };
                    TaskProgressManager.SaveTaskProgress(progress);
                });
            var restored = JsonConvert.DeserializeObject<TaskProgress>(File.ReadAllText(path))!;
            Assert.Equal(new[] { "A", "C" }, restored.ScriptGroupNames);
            TaskProgressManager.GenerNextProjectInfo(restored, [Group("A"), Group("C")]);
            Assert.Equal("A", restored.Next!.GroupName);
            Assert.Equal(1, restored.Next.Index);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
