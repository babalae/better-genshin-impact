using System.Collections.Concurrent;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.GameHosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.GameHosting;

/// <summary>
/// 运行调度的测试环境：真实的计划和账号存储，游戏、通知和关机都由替身记录，不启动任何程序。
/// </summary>
internal sealed class RunScheduleTestHost : IAccountRunHost, IRunScheduleEffects, IAsyncDisposable
{
    /// <summary>等待一个预期状态的上限。</summary>
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);

    /// <summary>独占的临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>打开着的游戏，键为账号 ID。</summary>
    private readonly ConcurrentDictionary<string, AccountGame> _games = new();

    /// <summary>已经接受、还没有结束的运行，键为账号 ID。</summary>
    private readonly ConcurrentDictionary<string, (RunSubmission Submission, TaskCompletionSource<PuloniaRunResult?> Completion)> _runs = new();

    /// <summary>账号名称，键为账号 ID。</summary>
    private readonly Dictionary<string, string> _names = [];

    /// <summary>按发生顺序记录的操作。</summary>
    private readonly ConcurrentQueue<string> _events = new();

    /// <summary>Pulonia 存储。</summary>
    public PuloniaTaskStore Store { get; }

    /// <summary>账号服务。</summary>
    public PuloniaAccountService Accounts { get; }

    /// <summary>时钟。</summary>
    public TestClock Clock { get; } = new();

    /// <summary>运行调度。</summary>
    public AccountRunScheduler Scheduler { get; private set; } = null!;

    /// <summary>随环境一起释放的服务。</summary>
    public List<IAsyncDisposable> Services { get; } = [];

    /// <summary>打开后停在登录页的账号。</summary>
    public HashSet<string> AccountsNeedingLogin { get; } = [];

    /// <summary>执行进程是否拒绝接受运行。</summary>
    public bool RejectsRuns { get; set; }

    /// <summary>按发生顺序记录的操作，例如“打开 小号”“开始 大号”“关闭 小号”。</summary>
    public string[] Events => _events.ToArray();

    /// <inheritdoc />
    public bool IsLocalGameRunning { get; set; }

    /// <summary>建立环境。</summary>
    private RunScheduleTestHost()
    {
        Store = new PuloniaTaskStore(_directory);
        Accounts = new PuloniaAccountService(Store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
    }

    /// <summary>建立环境并开始调度。</summary>
    /// <param name="accounts">账号名称和在哪里玩；名称以“无资料”结尾的没有登录资料</param>
    public static async Task<RunScheduleTestHost> CreateAsync(params (string Name, GamePlace Place)[] accounts)
    {
        var host = new RunScheduleTestHost();
        await host.Store.SaveAccountSettingsAsync(new PuloniaGenshinAccountSettings
        {
            Accounts = accounts.Select((account, index) => new PuloniaGenshinAccountProfile
            {
                Id = $"acc_{index + 1:x16}", Name = account.Name, Uid = $"10000000{index + 1}", Place = account.Place,
                ListText = account.Name.EndsWith("无资料") ? "" : "123****45"
            }).ToList()
        });
        foreach (var account in (await host.Accounts.LoadAccountsAsync()).Accounts)
        {
            host._names.Add(account.Id, account.Name);
        }

        await host.Store.SaveRunScheduleAsync(PuloniaTaskJson.Write(new PuloniaRunScheduleState()));
        host.StartScheduler();
        return host;
    }

    /// <summary>建立并启动一个新的运行调度，用于模拟软件重新启动。</summary>
    public void StartScheduler()
    {
        Scheduler = new AccountRunScheduler(Store, Accounts, this, this, NullLogger<AccountRunScheduler>.Instance, Clock)
        {
            CheckInterval = TimeSpan.FromMilliseconds(20), ReattachTimeout = TimeSpan.FromMilliseconds(400),
            RetryInterval = TimeSpan.FromMilliseconds(50)
        };
        Scheduler.Start();
    }

    /// <summary>停止运行调度，模拟主程序意外退出：状态文件保持原样，本机的游戏不再由 BetterGI 操作。</summary>
    public async Task StopSchedulerAsync()
    {
        await Scheduler.DisposeAsync();
        foreach (var game in _games.Values.Where(game => game.Place == GamePlace.Local))
        {
            _games.TryRemove(game.AccountId, out _);
        }
    }

    /// <summary>名称对应的账号 ID。</summary>
    public string Id(string name) => _names.First(item => item.Value == name).Key;

    /// <summary>保存一份计划。</summary>
    public Task<PuloniaTaskPlan> SavePlanAsync(string name = "每日", PuloniaCompletionAction action = PuloniaCompletionAction.None,
        params PuloniaTaskTrigger[] triggers) => Store.SavePlanAsync(new PuloniaTaskPlan
    {
        Name = name, RootTask = new PuloniaTask { Name = "根" }, Completion = new PuloniaPlanCompletion { Action = action }, Triggers = [.. triggers]
    });

    /// <summary>为一些账号开始一个计划。</summary>
    public Task<IReadOnlyList<string>> SubmitAsync(PuloniaTaskPlan plan, string[] names, PuloniaAccountRunMode mode = PuloniaAccountRunMode.Parallel,
        bool isAttended = false, PuloniaTaskBusyPolicy policy = PuloniaTaskBusyPolicy.Skip)
        => Scheduler.SubmitAsync(new AccountRunRequest(new PuloniaTaskRequest { PlanId = plan.Id, BusyPolicy = policy }, names.Select(Id).ToArray())
        {
            Mode = mode, IsAttended = isAttended
        });

    /// <summary>模拟用户自己打开游戏。</summary>
    public void OpenByUser(string name, GamePlace place) => SetGame(Id(name), place, new GameReport { IsRunning = true });

    /// <summary>让一个账号正在执行的运行结束，并像执行进程一样写入执行记录。</summary>
    public async Task FinishAsync(string name, PuloniaTaskRunStatus status = PuloniaTaskRunStatus.Succeeded)
    {
        await WaitAsync(() => _runs.ContainsKey(Id(name)), $"{name} 没有开始");
        await FinishRunAsync(Id(name), status);
    }

    /// <summary>等到最近的操作与预期一致。</summary>
    public async Task ExpectEventsAsync(params string[] expected)
    {
        await WaitAsync(() => Events.Length >= expected.Length, null);
        // 稍等片刻，确认没有多余的操作
        await Task.Delay(120);
        Assert.Equal(expected, Events);
    }

    /// <summary>等到一次运行结束，返回执行记录。</summary>
    public async Task<PuloniaTaskRunRecord> WaitForRecordAsync(string runId)
    {
        await WaitAsync(() => Directory.EnumerateFiles(_directory, runId + ".json", SearchOption.AllDirectories).Any()
            && Scheduler.FindAccount(runId) is null, $"运行 {runId} 没有结束");
        return (await Store.ListHistoryAsync()).Single(record => record.RunId == runId);
    }

    /// <summary>等到条件成立；超时后以说明失败，没有说明时直接返回，由后面的断言给出差异。</summary>
    public static async Task WaitAsync(Func<bool> condition, string? failure)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                if (failure is not null)
                {
                    Assert.Fail(failure);
                }

                return;
            }

            await Task.Delay(10);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<AccountGame> GetAll() => _games.Values.ToArray();

    /// <inheritdoc />
    public async Task OpenAsync(string accountId, bool isOtherPlaying, CancellationToken ct)
    {
        var place = (await Accounts.LoadAccountsAsync(ct)).Accounts.Single(account => account.Id == accountId).Place;
        _events.Enqueue((isOtherPlaying ? "换号打开 " : "打开 ") + _names[accountId]);
        if (AccountsNeedingLogin.Contains(accountId))
        {
            SetGame(accountId, place, new GameReport { IsStarting = true, NeedsLogin = true });
            try
            {
                while (AccountsNeedingLogin.Contains(accountId))
                {
                    await Task.Delay(10, ct);
                }
            }
            catch (OperationCanceledException)
            {
                _games.TryRemove(accountId, out _);
                throw;
            }
        }

        SetGame(accountId, place, new GameReport { IsRunning = true });
    }

    /// <inheritdoc />
    public Task CloseAsync(string accountId, bool keepsDesktop)
    {
        _events.Enqueue((keepsDesktop ? "换下 " : "关闭 ") + _names[accountId]);
        _games.TryRemove(accountId, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SubmitRunAsync(GamePlace place, RunSubmission submission, CancellationToken ct)
    {
        if (RejectsRuns)
        {
            return Task.FromException(new IOException("读取计划失败"));
        }

        var accountId = submission.Context.AccountId!;
        if (place == GamePlace.Local)
        {
            // 本机的运行自己打开游戏并换成目标账号
            foreach (var other in _games.Values.Where(game => game.Place == GamePlace.Local))
            {
                _games.TryRemove(other.AccountId, out _);
            }
        }

        Assert.True(_runs.TryAdd(accountId, (submission, new TaskCompletionSource<PuloniaRunResult?>(TaskCreationOptions.RunContinuationsAsynchronously))),
            "同一个账号同时执行了两个运行");
        SetGame(accountId, place, new GameReport
        {
            IsRunning = true, Activity = new GameActivity(default, submission.Context.RunId, null, false)
        });
        _events.Enqueue("开始 " + _names[accountId]);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<PuloniaRunResult?> WaitRunAsync(GamePlace place, string accountId, string runId, CancellationToken ct)
        => _runs.TryGetValue(accountId, out var run) && run.Submission.Context.RunId == runId
            ? run.Completion.Task.WaitAsync(ct)
            : Task.FromResult<PuloniaRunResult?>(null);

    /// <inheritdoc />
    public Task CancelRunAsync(GamePlace place, string accountId, string runId) => FinishRunAsync(accountId, PuloniaTaskRunStatus.Cancelled);

    /// <inheritdoc />
    public Task StopActivityAsync(string accountId)
    {
        _events.Enqueue("停止 " + _names[accountId]);
        SetGame(accountId, _games[accountId].Place, new GameReport { IsRunning = true });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void NotifyAttention(string message) => _events.Enqueue("通知 " + message);

    /// <inheritdoc />
    public Task FinishAsync(PuloniaCompletionAction action)
    {
        _events.Enqueue("完成后 " + action);
        return Task.CompletedTask;
    }

    /// <summary>停止调度并清理临时目录。</summary>
    public async ValueTask DisposeAsync()
    {
        await Scheduler.DisposeAsync();
        foreach (var service in Services)
        {
            await service.DisposeAsync();
        }

        Store.Dispose();
        Directory.Delete(_directory, true);
    }

    /// <summary>更新一个账号的游戏。</summary>
    private void SetGame(string accountId, GamePlace place, GameReport report) => _games[accountId] = new AccountGame(accountId, place, report);

    /// <summary>结束一次运行并写入执行记录。</summary>
    private async Task FinishRunAsync(string accountId, PuloniaTaskRunStatus status)
    {
        if (!_runs.TryRemove(accountId, out var run))
        {
            return;
        }

        await Store.ArchiveRunAsync(new PuloniaTaskRunRecord
        {
            RunId = run.Submission.Context.RunId, AccountId = accountId, Request = run.Submission.Request, PlanName = "每日",
            SnapshotJson = PuloniaTaskJson.EmptySnapshot, Status = status, Message = "结束", SubmittedAt = Clock.GetUtcNow(),
            StartedAt = Clock.GetUtcNow(), FinishedAt = Clock.GetUtcNow()
        });
        if (_games.TryGetValue(accountId, out var game))
        {
            SetGame(accountId, game.Place, new GameReport { IsRunning = true });
        }

        run.Completion.SetResult(new PuloniaRunResult(status, "结束"));
    }

    /// <summary>可以推进和回拨的时钟，等待仍使用真实时间。</summary>
    internal sealed class TestClock : TimeProvider
    {
        /// <summary>当前时间，原子读写。</summary>
        private long _ticks = DateTimeOffset.Parse("2026-10-04T04:00:02+08:00").UtcTicks;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        /// <summary>推进或回拨。</summary>
        public void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
    }
}
