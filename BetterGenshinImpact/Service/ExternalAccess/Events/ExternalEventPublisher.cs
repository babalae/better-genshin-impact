using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.GameHosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Events;

/// <summary>
/// 发布各账号的状态、计划运行和独立任务的变化，每条都带账号。游戏在哪个进程中都一样：
/// 收到变化通知后重新读取全部账号，与上次不同的才发布。
/// </summary>
public sealed class ExternalEventPublisher(
    ExternalEventHub events,
    ExternalDataChanges changes,
    AccountReader accountReader,
    IPuloniaAccountService accounts,
    AccountGameService games,
    PuloniaRunOverview overview,
    RunReader runReader,
    ILogger<ExternalEventPublisher> logger)
{
    /// <summary>收到通知后等待的时间，把短时间内的多次变化合并成一次。</summary>
    private static readonly TimeSpan MergeInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>有计划正在运行时的检查间隔：后台进程先通知状态，稍后才写入运行记录。</summary>
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(1);

    /// <summary>有变化时立即检查，不等下一次间隔。</summary>
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>上次发布的各账号状态，以账号 ID 索引；只在发布循环中使用。</summary>
    private Dictionary<string, AccountDto> _accounts = [];

    /// <summary>上次发布的没有结束的运行，以运行 ID 索引；只在发布循环中使用。</summary>
    private readonly Dictionary<string, RunDto> _activeRuns = [];

    /// <summary>已经见过的运行 ID，用来发现两次检查之间就已结束的运行；只在发布循环中使用。</summary>
    private readonly HashSet<string> _knownRuns = [];

    /// <summary>各账号上次发布的独立任务运行，以账号 ID 索引；只在发布循环中使用。</summary>
    private readonly Dictionary<string, string> _soloRuns = [];

    /// <summary>开始发布事件，直到取消。开始时的状态不发布，由调用方查询。</summary>
    /// <param name="ct">取消令牌。</param>
    public void Start(CancellationToken ct)
    {
        games.Changed += RequestCheck;
        overview.Changed += RequestCheck;
        accounts.AccountsChanged += (_, _) =>
        {
            changes.Mark(ExternalDataKind.Accounts);
            RequestCheck();
        };
        _ = RunAsync(ct);
    }

    /// <summary>重复检查，直到取消；单次失败只写日志。</summary>
    private async Task RunAsync(CancellationToken ct)
    {
        var isFirst = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PublishAccountsAsync(isFirst, ct).ConfigureAwait(false);
                await PublishRunsAsync(isFirst, ct).ConfigureAwait(false);
                isFirst = false;
                await _signal.WaitAsync(_activeRuns.Count > 0 ? ActiveInterval : Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                await Task.Delay(MergeInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 软件退出
            }
            catch (Exception exception)
            {
                logger.LogDebug(exception, "读取账号和运行的变化失败，稍后重试");
                await Task.Delay(ActiveInterval, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>发布变化的账号状态和独立任务。</summary>
    /// <param name="isFirst">是否为开始时的状态，只记录不发布。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task PublishAccountsAsync(bool isFirst, CancellationToken ct)
    {
        var current = await accountReader.ListAsync(ct).ConfigureAwait(false);
        foreach (var account in current)
        {
            if (!isFirst && _accounts.GetValueOrDefault(account.Id) != account)
            {
                events.Publish("account.changed", account, account.Id);
            }

            if (games.Find(account.Id)?.Report.SoloRun is { } soloRun && _soloRuns.GetValueOrDefault(account.Id) != soloRun)
            {
                _soloRuns[account.Id] = soloRun;
                if (!isFirst)
                {
                    events.Publish("soloRun.changed", JsonNode.Parse(soloRun), account.Id);
                }
            }
        }

        _accounts = current.ToDictionary(account => account.Id);
    }

    /// <summary>发布变化的计划运行，按提交顺序。</summary>
    /// <param name="isFirst">是否为开始时的状态，只记录不发布。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task PublishRunsAsync(bool isFirst, CancellationToken ct)
    {
        foreach (var run in (await overview.ListAsync(ct).ConfigureAwait(false)).Runs.Reverse())
        {
            var isActive = PuloniaTaskRunClassifier.IsActive(run.Status);
            var isNew = _knownRuns.Add(run.RunId);
            var last = _activeRuns.GetValueOrDefault(run.RunId);
            // 早已结束的运行不再变化
            if (!isActive && !isNew && last is null)
            {
                continue;
            }

            var current = runReader.Read(run);
            if (!isFirst && current != last)
            {
                events.Publish("run.changed", current, run.AccountId);
            }

            if (isActive)
            {
                _activeRuns[run.RunId] = current;
            }
            else
            {
                _activeRuns.Remove(run.RunId);
            }
        }
    }

    /// <summary>请求立即检查；已经有请求时合并。</summary>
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
