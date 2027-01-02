using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 汇总当前进程所操作的游戏的状态。主程序和后台进程使用同一份代码，因此本机、桌面分身和网页版云原神的状态含义一致。
/// </summary>
public sealed class GameReporter : BackgroundService
{
    /// <summary>
    /// 游戏打开期间的检查间隔：暂停、任务进度和旧任务没有变化通知。
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 游戏运行环境。
    /// </summary>
    private readonly GameRuntimeService _runtime;

    /// <summary>
    /// 打开并进入游戏的过程。
    /// </summary>
    private readonly GameEntryService _entry;

    /// <summary>
    /// 游戏里登录的账号。
    /// </summary>
    private readonly GameLoginWatcher _login;

    /// <summary>
    /// 网页版云原神窗口。
    /// </summary>
    private readonly WebPageRuntimeProvider _webPage;

    /// <summary>
    /// 正在运行的任务。
    /// </summary>
    private readonly ActivityReader _activities;

    /// <summary>
    /// 计划的运行。
    /// </summary>
    private readonly IPuloniaTaskService _tasks;

    /// <summary>
    /// 独立任务。
    /// </summary>
    private readonly SoloTaskExecutionService _soloTasks;

    /// <summary>
    /// 独立任务的运行记录。
    /// </summary>
    private readonly SoloRunHistory _soloRuns;

    /// <summary>
    /// 计划的执行进度。
    /// </summary>
    private readonly RunReader _runs;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger<GameReporter> _logger;

    /// <summary>
    /// 有变化时立即检查，不等下一次间隔。
    /// </summary>
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>
    /// 失去连接时正在执行的计划；重新打开后清除。
    /// </summary>
    private volatile GameActivity? _interrupted;

    /// <summary>
    /// 网页版云原神窗口是否显示在桌面上；只能在界面线程读取，变化时记下。
    /// </summary>
    private volatile bool _isWindowVisible;

    /// <summary>
    /// 不是计划的任务没有记录开始时间，以第一次看到它的时间为准；只在检查循环中使用。
    /// </summary>
    private GameActivity? _lastActivity;

    /// <summary>
    /// 创建状态汇总并监听变化。
    /// </summary>
    public GameReporter(GameRuntimeService runtime, GameEntryService entry, GameLoginWatcher login, WebPageRuntimeProvider webPage, ActivityReader activities,
        IPuloniaTaskService tasks, SoloTaskExecutionService soloTasks, SoloRunHistory soloRuns, RunReader runs, ILogger<GameReporter> logger)
    {
        _runtime = runtime;
        _entry = entry;
        _login = login;
        _webPage = webPage;
        _activities = activities;
        _tasks = tasks;
        _soloTasks = soloTasks;
        _soloRuns = soloRuns;
        _runs = runs;
        _logger = logger;
        runtime.Started += OnRuntimeStarted;
        runtime.Stopped += OnChanged;
        runtime.StartingChanged += OnChanged;
        runtime.StartFailed += OnChanged;
        runtime.Lost += OnRuntimeLost;
        entry.Changed += RequestCheck;
        login.Changed += RequestCheck;
        tasks.RunChanged += OnChanged;
        soloTasks.StatusChanged += OnChanged;
        soloRuns.Changed += _ => RequestCheck();
        webPage.IsHostOnDesktopChanged += OnWindowChanged;
        webPage.NeedsLoginChanged += OnChanged;
    }

    /// <summary>
    /// 最近一次汇总的状态。
    /// </summary>
    public GameReport Current { get; private set; } = GameReport.Closed;

    /// <summary>
    /// <see cref="Current"/> 变化，在后台线程上触发。
    /// </summary>
    public event Action? Changed;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 首次检查要等计划的运行状态从磁盘恢复，不能阻塞宿主启动
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var report = await ReadAsync(stoppingToken).ConfigureAwait(false);
                if (report != Current)
                {
                    Current = report;
                    Changed?.Invoke();
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogDebug(exception, "读取游戏状态失败，稍后重试");
            }

            var isIdle = Current is { IsRunning: false, IsStarting: false, Activity: null };
            try
            {
                await _signal.WaitAsync(isIdle ? Timeout.InfiniteTimeSpan : PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 读取当前状态。
    /// </summary>
    private async Task<GameReport> ReadAsync(CancellationToken ct)
    {
        var (activity, queuedRuns) = await _activities.ReadAsync(ct).ConfigureAwait(false);
        _lastActivity = activity is null ? null : await ReadActivityAsync(activity, ct).ConfigureAwait(false);
        return new GameReport
        {
            IsStarting = _runtime.IsStarting || _entry.IsOpening,
            IsRunning = _runtime.IsRunning,
            IsEntering = _runtime.Current is { IsEntering: true },
            LoginAccountId = _runtime.IsRunning ? _login.AccountId : null,
            NeedsLogin = _webPage.NeedsLogin,
            IsLost = _runtime.IsLost,
            Error = _runtime.LastStartError ?? _entry.Error,
            IsWindowVisible = _isWindowVisible,
            Activity = _lastActivity,
            QueuedRuns = queuedRuns,
            SoloRun = _soloRuns.List() is [var soloRun, ..] ? JsonSerializer.Serialize(soloRun, ExternalAccessJson.WriteOptions) : null,
            Interrupted = _runtime.IsLost ? _interrupted : null
        };
    }

    /// <summary>
    /// 补充计划的账号和进度。
    /// </summary>
    private async Task<GameActivity> ReadActivityAsync(ActivityDto activity, CancellationToken ct)
    {
        var result = new GameActivity(activity.Kind, activity.Id, activity.Name, activity.Paused);
        if (activity is not { Kind: ActivityKind.Run, Id: { } runId })
        {
            return result with
            {
                SoloTaskId = activity.Kind == ActivityKind.SoloRun ? _soloTasks.GetStatus().TaskId : null,
                StartedAt = _lastActivity is { } last && last.Kind == result.Kind && last.Id == result.Id
                    ? last.StartedAt
                    : DateTimeOffset.Now
            };
        }

        var run = await _tasks.GetRunAsync(runId, ct).ConfigureAwait(false);
        var progress = _runs.Read(run).Progress;
        return result with
        {
            StartedAt = run.StartedAt ?? DateTimeOffset.Now,
            PlanId = run.PlanId,
            AccountId = run.AccountId,
            LoginRequest = run.IsWaitingForLogin ? run.Message : null,
            TaskAddress = run.CurrentTaskAddress,
            TaskName = progress?.TaskName,
            Index = progress?.Index ?? 0,
            Total = progress?.Total ?? 0
        };
    }

    /// <summary>
    /// 失去连接：任务随后会被停止，先记下正在执行的计划。
    /// </summary>
    private void OnRuntimeLost(object? sender, EventArgs e)
    {
        _interrupted = Current.Activity is { Kind: ActivityKind.Run } activity ? activity : null;
        OnChanged(sender, e);
    }

    /// <summary>
    /// 重新进入游戏后不再提示继续上次的计划。
    /// </summary>
    private void OnRuntimeStarted(object? sender, EventArgs e)
    {
        _interrupted = null;
        OnChanged(sender, e);
    }

    /// <summary>
    /// 网页版云原神窗口显示或收起，在界面线程上触发。
    /// </summary>
    private void OnWindowChanged(object? sender, EventArgs e)
    {
        _isWindowVisible = _webPage.IsHostOnDesktop;
        OnChanged(sender, e);
    }

    /// <summary>
    /// 游戏、任务等有变化。
    /// </summary>
    private void OnChanged(object? sender, EventArgs e) => RequestCheck();

    /// <summary>
    /// 请求立即检查；已经有请求时合并。
    /// </summary>
    private void RequestCheck()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // 已经请求过，还没有开始检查
        }
    }
}
