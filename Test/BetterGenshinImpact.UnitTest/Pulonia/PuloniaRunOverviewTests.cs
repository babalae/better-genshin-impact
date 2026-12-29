using System.Runtime.CompilerServices;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 执行记录的跨实例运行视图（统筹设计 6.5）：合并本实例运行、其他实例 <c>instances/*/state.json</c> 与共享历史，
/// 同一运行以历史为准；本实例的 state.json 不从磁盘读取；修改标记的变化与按标记缓存；读不出的 state.json 进入失败列表。
/// 另覆盖本实例续跑其他实例在本实例启动后归档的运行。其他实例用指向同一目录的独立存储对象模拟，不启动主程序、不触碰游戏。
/// </summary>
public sealed class PuloniaRunOverviewTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触程序真实 User/Pulonia。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>样本运行所属的计划 ID；历史写在 history/&lt;计划 ID&gt;/ 下。</summary>
    private const string PlanId = "overview-test";

    /// <summary>主实例（本实例）的实例键。</summary>
    private const string Primary = PuloniaInstanceKey.Primary;

    /// <summary>云原神实例“a”的实例键。</summary>
    private static readonly string KeyA = PuloniaInstanceKey.ForWebView("a");

    /// <summary>云原神实例“b”的实例键。</summary>
    private static readonly string KeyB = PuloniaInstanceKey.ForWebView("b");

    /// <summary>
    /// 合并：其他实例 state.json 中的排队、活动与待归档运行出现在结果中；同一运行同时在其他实例 state 与历史中时以历史为准、不重复；
    /// 本实例的运行取自任务服务，磁盘上本实例的 state.json 不读取。
    /// </summary>
    [Fact]
    public async Task List_MergesOtherInstanceStatesWithHistory()
    {
        using var store = new PuloniaTaskStore(_directory);
        using var otherStore = new PuloniaTaskStore(_directory);
        // 1. 实例 a：一个排队、一个运行中；实例 b：一个待归档，且已写入共享历史（历史中的消息不同）
        var queued = Record(KeyA, PuloniaTaskRunStatus.Queued, "a 排队中");
        var active = Record(KeyA, PuloniaTaskRunStatus.Running, "a 运行中");
        await otherStore.SaveStateAsync(KeyA, new PuloniaTaskState { PendingRequests = [queued], ActiveRun = active });
        var pendingArchive = Record(KeyB, PuloniaTaskRunStatus.Succeeded, "b 待归档");
        await otherStore.SaveStateAsync(KeyB, new PuloniaTaskState { PendingArchives = [pendingArchive] });
        await otherStore.ArchiveRunAsync(Record(KeyB, PuloniaTaskRunStatus.Succeeded, "b 已归档", pendingArchive.RunId));
        // 2. 磁盘上本实例的 state.json 有一个排队请求；本实例的运行只来自任务服务
        var ownOnDisk = Record(Primary, PuloniaTaskRunStatus.Queued, "磁盘上的本实例排队");
        await otherStore.SaveStateAsync(Primary, new PuloniaTaskState { PendingRequests = [ownOnDisk] });
        var service = new FakeTaskService();
        var local = Record(Primary, PuloniaTaskRunStatus.Running, "本实例运行中");
        service.Runs.Add(new PuloniaTaskRunView(local, isHistorical: false));
        var overview = new PuloniaRunOverview(service, store, Primary);

        var result = await overview.ListAsync();

        Assert.Empty(result.StateFailures);
        Assert.Equal(new[] { queued.RunId, active.RunId, pendingArchive.RunId, local.RunId }.Order(),
            result.Runs.Select(run => run.RunId).Order());
        Assert.True(result.Runs.Single(run => run.RunId == queued.RunId) is
            { Status: PuloniaTaskRunStatus.Queued, IsHistorical: false, Message: "a 排队中" });
        Assert.Equal(KeyA, result.Runs.Single(run => run.RunId == active.RunId).Instance);
        var archived = result.Runs.Single(run => run.RunId == pendingArchive.RunId);
        Assert.True(archived.IsHistorical);
        Assert.Equal("b 已归档", archived.Message);
        Assert.Equal("本实例运行中", result.Runs.Single(run => run.RunId == local.RunId).Message);
        Assert.DoesNotContain(result.Runs, run => run.RunId == ownOnDisk.RunId);
        Assert.Equal(overview.GetChangeStamp(), result.ChangeStamp);
        // 3. 各实例正在执行的运行：本实例与 a，各一个活动运行
        var running = await overview.ListActiveRunsAsync();
        Assert.Equal(2, running.Count);
        Assert.Equal((local.RunId, active.RunId), (running[Primary].RunId, running[KeyA].RunId));
    }

    /// <summary>
    /// 修改标记：其他实例写入或改写 state.json、新增历史文件时变化；没有变化或只改本实例的 state.json 时相同。
    /// 标记不变时复用缓存的历史（原地改写历史文件并保持目录时间与文件数，读取结果不变），标记变化后重新读取。
    /// </summary>
    [Fact]
    public async Task ChangeStamp_TracksOtherStatesAndHistory_AndHistoryIsCachedByStamp()
    {
        using var store = new PuloniaTaskStore(_directory);
        using var otherStore = new PuloniaTaskStore(_directory);
        var overview = new PuloniaRunOverview(new FakeTaskService(), store, Primary);
        var empty = overview.GetChangeStamp();
        Assert.Equal(empty, (await overview.ListAsync()).ChangeStamp);
        Assert.Equal(empty, overview.GetChangeStamp());

        // 1. 其他实例写入 state.json：变化；未再写入时相同
        await otherStore.SaveStateAsync(KeyA, new PuloniaTaskState { PendingRequests = [Record(KeyA, PuloniaTaskRunStatus.Queued, "排队一")] });
        var withState = overview.GetChangeStamp();
        Assert.NotEqual(empty, withState);
        Assert.Equal(withState, overview.GetChangeStamp());

        // 2. 改写 state.json：变化
        await otherStore.SaveStateAsync(KeyA, new PuloniaTaskState
        {
            Sequence = 1,
            PendingRequests = [Record(KeyA, PuloniaTaskRunStatus.Queued, "排队一"), Record(KeyA, PuloniaTaskRunStatus.Queued, "排队二")]
        });
        var rewritten = overview.GetChangeStamp();
        Assert.NotEqual(withState, rewritten);

        // 3. 本实例自己的 state.json 不计入标记
        await otherStore.SaveStateAsync(Primary, new PuloniaTaskState { PendingRequests = [Record(Primary, PuloniaTaskRunStatus.Queued, "本实例")] });
        Assert.Equal(rewritten, overview.GetChangeStamp());

        // 4. 新增历史文件：变化；读取结果记下同一标记
        var history = Record(KeyA, PuloniaTaskRunStatus.Failed, "原消息");
        await otherStore.ArchiveRunAsync(history);
        var withHistory = overview.GetChangeStamp();
        Assert.NotEqual(rewritten, withHistory);
        var listed = await overview.ListAsync();
        Assert.Equal(withHistory, listed.ChangeStamp);
        Assert.Equal("原消息", listed.Runs.Single(run => run.RunId == history.RunId).Message);
        // 同一计划再归档一份：文件数变化
        await otherStore.ArchiveRunAsync(Record(KeyA, PuloniaTaskRunStatus.Succeeded, "第二份"));
        var withSecond = overview.GetChangeStamp();
        Assert.NotEqual(withHistory, withSecond);
        Assert.Equal(2, (await overview.ListAsync()).Runs.Count(run => run.IsHistorical));

        // 5. 原地改写历史文件，并恢复目录时间（文件数不变）：标记不变，复用缓存，不重读历史
        var historyRoot = Path.Combine(_directory, "history");
        var planDirectory = Path.Combine(historyRoot, PlanId);
        var rootTime = Directory.GetLastWriteTimeUtc(historyRoot);
        var planTime = Directory.GetLastWriteTimeUtc(planDirectory);
        await File.WriteAllTextAsync(Path.Combine(planDirectory, history.RunId + ".json"),
            PuloniaTaskJson.WriteRunRecord(Record(KeyA, PuloniaTaskRunStatus.Failed, "改写后", history.RunId)));
        Directory.SetLastWriteTimeUtc(planDirectory, planTime);
        Directory.SetLastWriteTimeUtc(historyRoot, rootTime);
        Assert.Equal(withSecond, overview.GetChangeStamp());
        Assert.Equal("原消息", (await overview.ListAsync()).Runs.Single(run => run.RunId == history.RunId).Message);

        // 6. 目录时间变化后标记变化，重新读取历史
        Directory.SetLastWriteTimeUtc(planDirectory, planTime.AddMinutes(1));
        Assert.NotEqual(withSecond, overview.GetChangeStamp());
        Assert.Equal("改写后", (await overview.ListAsync()).Runs.Single(run => run.RunId == history.RunId).Message);
    }

    /// <summary>
    /// 读不出的其他实例 state.json 进入失败列表而不抛出，其余实例照常显示；执行记录页据此提示，文件修好后提示清除。
    /// </summary>
    [Fact]
    public async Task UnreadableState_IsReportedWithoutThrowing()
    {
        using var store = new PuloniaTaskStore(_directory);
        using var otherStore = new PuloniaTaskStore(_directory);
        var queued = Record(KeyA, PuloniaTaskRunStatus.Queued, "a 排队中");
        await otherStore.SaveStateAsync(KeyA, new PuloniaTaskState { PendingRequests = [queued] });
        var badPath = Path.Combine(_directory, "instances", "webview-b", "state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(badPath)!);
        await File.WriteAllTextAsync(badPath, "{ 损坏");
        var service = new FakeTaskService();
        var overview = new PuloniaRunOverview(service, store, Primary);

        // 1. 坏文件进入失败列表，其他实例的运行照常显示；标题栏的活动运行查询同样不抛出
        var result = await overview.ListAsync();
        Assert.Equal(queued.RunId, Assert.Single(result.Runs).RunId);
        var failure = Assert.Single(result.StateFailures);
        Assert.Equal(Path.GetFullPath(badPath), Path.GetFullPath(failure.Path));
        Assert.False(string.IsNullOrWhiteSpace(failure.Message));
        Assert.Empty(await overview.ListActiveRunsAsync());
        Assert.Equal("{ 损坏", await File.ReadAllTextAsync(badPath));

        // 2. 执行记录页显示说明，文件修好后清除
        var vm = new PuloniaTaskHistoryViewModel(service, store, overview);
        await vm.RefreshAsync();
        Assert.Contains("云原神", vm.StatusMessage);
        Assert.Contains("无法读取", vm.StatusMessage);
        Assert.Equal(queued.RunId, Assert.Single(vm.Runs).RunId);
        await otherStore.SaveStateAsync(KeyB, new PuloniaTaskState());
        await vm.RefreshAsync();
        Assert.Equal(string.Empty, vm.StatusMessage);
        Assert.Empty((await overview.ListAsync()).StateFailures);
    }

    /// <summary>只清理本测试的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// 建立序列化必要字段齐全的运行记录；未结束的状态没有结束时间，排队的没有开始时间。
    /// </summary>
    /// <param name="instance">执行实例键</param>
    /// <param name="status">运行状态</param>
    /// <param name="message">状态消息，用于区分同一运行的不同版本</param>
    /// <param name="runId">运行 ID；为空时新建</param>
    private static PuloniaTaskRunRecord Record(string instance, PuloniaTaskRunStatus status, string message, string? runId = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new PuloniaTaskRunRecord
        {
            RunId = runId ?? PuloniaId.NewRunId(DateTimeOffset.Now),
            Instance = instance,
            Request = new PuloniaTaskRequest { PlanId = PlanId },
            PlanName = "跨实例样本",
            SnapshotJson = "{}",
            Status = status,
            Message = message,
            SubmittedAt = now,
            StartedAt = status == PuloniaTaskRunStatus.Queued ? null : now,
            FinishedAt = PuloniaTaskRunClassifier.IsActive(status) ? null : now
        };
    }

    /// <summary>
    /// 本实例任务服务的替身：只提供给定的本实例运行，供跨实例运行视图与执行记录页读取；其余操作在本测试中不应调用。
    /// </summary>
    private sealed class FakeTaskService : IPuloniaTaskService
    {
        /// <summary>本实例内存中的运行，由测试直接填入。</summary>
        public List<PuloniaTaskRunView> Runs { get; } = [];

        /// <inheritdoc />
        public IReadOnlyList<PuloniaTaskDefinition> Definitions { get; } = [];

        /// <inheritdoc />
        public string? RecoveryNotice => null;

        /// <inheritdoc />
        public event EventHandler<PuloniaTaskRunChangedEventArgs>? RunChanged { add { } remove { } }

        /// <inheritdoc />
        public Task<IReadOnlyList<PuloniaTaskRunView>> ListRunsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PuloniaTaskRunView>>(Runs.ToArray());

        /// <inheritdoc />
        public Task<string> EnqueueAsync(PuloniaTaskRequest request, PuloniaRunContext? context = null, PuloniaTaskPlan? transientPlan = null,
            CancellationToken ct = default) => throw Unexpected();

        /// <inheritdoc />
        public Task<PuloniaTaskRunView> GetRunAsync(string runId, CancellationToken ct = default) => throw Unexpected();

        /// <inheritdoc />
        public Task<PuloniaTaskRunView> WaitForCompletionAsync(string runId, CancellationToken ct = default) => throw Unexpected();

        /// <inheritdoc />
        public Task CancelAsync(string runId, CancellationToken ct = default) => throw Unexpected();

        /// <inheritdoc />
        public Task RequestCancelAsync(string runId, CancellationToken ct = default) => throw Unexpected();

        /// <inheritdoc />
        public Task<PuloniaTaskRunPreview> PreviewAsync(PuloniaTaskRequest request, string? accountId = null, CancellationToken ct = default)
            => throw Unexpected();

        /// <summary>本测试不应调用的操作。</summary>
        /// <param name="member">被调用的成员名</param>
        private static NotSupportedException Unexpected([CallerMemberName] string member = "")
            => new($"跨实例运行视图测试不应调用 {member}。");
    }
}
