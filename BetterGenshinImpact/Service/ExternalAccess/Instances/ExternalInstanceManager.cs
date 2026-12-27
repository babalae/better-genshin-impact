using BetterGenshinImpact.Infrastructure.WebView;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Instances;

/// <summary>
/// 主实例的实例发现与管理：汇总全部已知实例的状态，负责启动、清理和删除。
/// 接口就绪的子实例由调用方直接访问，这里不提供控制它们的方法。
/// </summary>
public sealed class ExternalInstanceManager(
    InstanceService instanceService,
    WebViewInstanceStore webViewStore,
    WebViewInstanceLauncher webViewLauncher,
    ChildSessionService childSession,
    ExternalAccessState localState,
    ExternalEventHub events,
    ILogger<ExternalInstanceManager> logger)
{
    /// <summary>检查实例状态的间隔；上报和断开连接会立即触发检查，定时检查用于发现进程退出和等待超时。</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    /// <summary>保证同一时间只有一个刷新或操作在进行，避免重复启动。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>各子实例的启动过程，键为实例 ID。</summary>
    private readonly Dictionary<string, StartTracker> _trackers = [];

    /// <summary>最近一次发现的实例，键为实例 ID；首次检查前为 null。</summary>
    private Dictionary<string, ExternalInstanceDto>? _known;

    /// <summary>持续检查实例状态并发布变化，直到取消。</summary>
    public async Task WatchAsync(CancellationToken ct)
    {
        using var changed = new SemaphoreSlim(0);
        void OnChanged(object? sender, EventArgs args) => changed.Release();
        instanceService.ConnectedInstancesChanged += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await ListAsync(ct).ConfigureAwait(false);
                await changed.WaitAsync(RefreshInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 服务停止
        }
        finally
        {
            instanceService.ConnectedInstancesChanged -= OnChanged;
        }
    }

    /// <summary>列出全部已知实例，包括没有启动的。</summary>
    public Task<IReadOnlyList<ExternalInstanceDto>> ListAsync(CancellationToken ct)
        => RunExclusiveAsync(async () =>
        {
            await RefreshAsync();
            return (IReadOnlyList<ExternalInstanceDto>)_known!.Values.ToArray();
        }, ct);

    /// <summary>取得一个实例。</summary>
    public Task<ExternalInstanceDto> GetAsync(string id, CancellationToken ct) => RunExclusiveAsync(() => FindAsync(id), ct);

    /// <summary>新建云原神实例，不启动。</summary>
    public Task<ExternalInstanceDto> CreateAsync(string name, CancellationToken ct)
        => RunExclusiveAsync(() => FindAsync(ExternalInstanceIdentity.ForWebView(webViewStore.Create(name)).Id), ct);

    /// <summary>启动实例，不等待就绪；正在启动或已经就绪时直接返回当前信息。</summary>
    public Task<ExternalInstanceDto> StartAsync(string id, CancellationToken ct) => RunExclusiveAsync(async () =>
    {
        var instance = await FindAsync(id);
        if (instance.State is ExternalInstanceState.Ready or ExternalInstanceState.Starting)
        {
            return instance;
        }

        if (instance.Type == BetterGiInstanceType.ChildSession)
        {
            StartChildSession(GetTracker(id));
        }
        else
        {
            StartWebView(instance);
        }

        return await FindAsync(id);
    }, ct);

    /// <summary>清理没有就绪接口的实例；就绪的实例由调用方直接关闭。</summary>
    public Task<ExternalInstanceDto> StopAsync(string id, CancellationToken ct) => RunExclusiveAsync(async () =>
    {
        var instance = await FindAsync(id);
        if (instance.State == ExternalInstanceState.Ready)
        {
            throw CreateRunningError(instance, "实例的接口可用，请直接调用该实例的 /system/shutdown。");
        }

        GetTracker(id).Failure = null;
        if (instance.Type == BetterGiInstanceType.ChildSession)
        {
            await ExternalDispatch.OnUiAsync(childSession.CloseAsync);
        }
        else if (instance.State != ExternalInstanceState.Stopped)
        {
            var endpoint = FindEndpoint(instance.Type, instance.Name)
                           ?? throw new InvalidOperationException("实例没有连接到主实例，无法通知它退出，请在电脑上手动关闭。");
            await instanceService.CloseChildInstanceAsync(endpoint, ct);
        }

        return await FindAsync(id);
    }, ct);

    /// <summary>删除已停止的云原神实例，包括登录状态。</summary>
    public Task DeleteAsync(string id, bool confirmed, CancellationToken ct) => RunExclusiveAsync(async () =>
    {
        var instance = await FindAsync(id);
        if (instance.Type != BetterGiInstanceType.WebView)
        {
            throw new ArgumentException("只能删除云原神实例。");
        }

        if (instance.State != ExternalInstanceState.Stopped)
        {
            throw CreateRunningError(instance, "实例正在运行，请先关闭再删除。");
        }

        if (!confirmed)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsConfirm,
                $"删除实例“{instance.Name}”会同时删除登录状态，不能恢复。确认后请带 confirmed=true 重试。");
        }

        webViewStore.Delete(instance.Name);
        _trackers.Remove(id);
        await RefreshAsync();
        return true;
    }, ct);

    /// <summary>是否有子实例在运行，主实例退出前检查。</summary>
    public async Task<bool> HasRunningChildAsync(CancellationToken ct)
        => (await ListAsync(ct)).Any(item => item.Type != BetterGiInstanceType.Primary && item.State != ExternalInstanceState.Stopped);

    /// <summary>独占执行一次刷新或操作。</summary>
    private async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>刷新后查找子实例或主实例。</summary>
    private async Task<ExternalInstanceDto> FindAsync(string id)
    {
        await RefreshAsync();
        return _known!.GetValueOrDefault(id) ?? throw new KeyNotFoundException($"没有实例 {id}。");
    }

    /// <summary>重新收集全部实例的状态，并发布与上次相比的变化。</summary>
    private async Task RefreshAsync()
    {
        var primary = ExternalInstanceIdentity.Primary;
        var current = new List<ExternalInstanceDto>
        {
            new(primary.Id, primary.Key, primary.Name, primary.Type, ExternalInstanceState.Ready, localState.BaseUrl, null),
            ResolveChild(ExternalInstanceIdentity.ChildSession, await ExternalDispatch.OnUiAsync(childSession.HasActiveOwnedChildSession))
        };
        current.AddRange(webViewStore.List().Select(name =>
            ResolveChild(ExternalInstanceIdentity.ForWebView(name), WebViewInstanceStore.IsRunning(name))));

        var previous = _known;
        _known = current.ToDictionary(item => item.Id);
        if (previous is null)
        {
            return;
        }

        foreach (var item in current.Where(item => previous.GetValueOrDefault(item.Id) != item))
        {
            events.Publish("instance.changed", item);
        }

        foreach (var id in previous.Keys.Where(id => !_known.ContainsKey(id)))
        {
            events.Publish("instance.deleted", new { id });
        }
    }

    /// <summary>更新子实例的启动过程并推导它的状态。</summary>
    /// <param name="identity">实例身份。</param>
    /// <param name="exists">实例进程或会话是否存在。</param>
    private ExternalInstanceDto ResolveChild(ExternalInstanceIdentity identity, bool exists)
    {
        var tracker = GetTracker(identity.Id);
        var endpoint = FindEndpoint(identity.Type, identity.Name);
        var report = endpoint is null ? null : instanceService.GetExternalAccessReport(endpoint);
        // 新进程取得实例名互斥体、桌面分身建立会话之前，用启动过程本身判断是否在运行
        var isRunning = exists || endpoint is not null || tracker.IsLaunching;

        if (!isRunning)
        {
            tracker.StartingSince = null;
        }
        else if (report is not null)
        {
            // 已经上报过：之后断开连接时直接视为不可用，不再重新等待
            tracker.StartingSince = DateTimeOffset.MinValue;
            tracker.Failure = null;
        }
        else
        {
            // 从界面启动的实例在首次发现时开始计时
            tracker.StartingSince ??= DateTimeOffset.UtcNow;
        }

        return new ExternalInstanceFacts(isRunning, report, tracker.StartingSince, tracker.Failure)
            .Resolve(identity, DateTimeOffset.UtcNow);
    }

    /// <summary>启动云原神实例的进程。</summary>
    private void StartWebView(ExternalInstanceDto instance)
    {
        if (instance.State == ExternalInstanceState.Unavailable)
        {
            throw CreateRunningError(instance, "实例仍在运行但没有可用的接口，请先停止再启动。");
        }

        if (!WebViewRuntime.IsAvailable)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsInput, "没有安装 WebView2 运行时，请先在电脑上安装。",
                new { downloadUrl = WebViewRuntime.DownloadUrl });
        }

        var tracker = GetTracker(instance.Id);
        tracker.ProcessId = webViewLauncher.Launch(instance.Name);
        tracker.StartingSince = DateTimeOffset.UtcNow;
    }

    /// <summary>在后台启动桌面分身；会话已经存在时只重新启动其中的 BetterGI。</summary>
    private void StartChildSession(StartTracker tracker)
    {
        tracker.StartingSince = DateTimeOffset.UtcNow;
        tracker.Failure = null;
        tracker.IsConnecting = true;
        ExternalDispatch.RunInBackground(logger, "启动桌面分身", async () =>
        {
            string? failure = null;
            try
            {
                await ExternalDispatch.OnUiAsync(async () =>
                {
                    if (childSession.HasActiveOwnedChildSession() && childSession.ConnectedState == 1)
                    {
                        await childSession.LaunchBetterGiAsync();
                        return;
                    }

                    await childSession.StartAsync();
                    if (childSession.ConnectedState != 1)
                    {
                        failure = childSession.StatusText;
                    }
                });
            }
            catch (Exception exception)
            {
                failure = exception.GetBaseException().Message;
                throw;
            }
            finally
            {
                tracker.Failure = failure;
                tracker.IsConnecting = false;
            }
        });
    }

    /// <summary>查找在线子实例的 IPC 端点。</summary>
    private InstanceEndpoint? FindEndpoint(BetterGiInstanceType type, string name)
        => instanceService.GetConnectedChildInstances().FirstOrDefault(endpoint => endpoint.InstanceType == type
            && (type == BetterGiInstanceType.ChildSession
                || string.Equals(endpoint.InstanceName, name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>取得实例的启动过程。</summary>
    private StartTracker GetTracker(string id)
    {
        if (!_trackers.TryGetValue(id, out var tracker))
        {
            _trackers[id] = tracker = new StartTracker();
        }

        return tracker;
    }

    /// <summary>实例正在运行时的错误；接口就绪时附带它的地址。</summary>
    private static ExternalAccessException CreateRunningError(ExternalInstanceDto instance, string message)
        => new(ExternalErrorCodes.InstanceRunning, message, new { state = instance.State, baseUrl = instance.BaseUrl });

    /// <summary>一个子实例的启动过程。</summary>
    private sealed class StartTracker
    {
        /// <summary>开始等待接口就绪的时间。</summary>
        public DateTimeOffset? StartingSince { get; set; }

        /// <summary>由接口启动的云原神实例进程。</summary>
        public int? ProcessId { get; set; }

        /// <summary>是否正在建立桌面分身会话。</summary>
        public volatile bool IsConnecting;

        /// <summary>最近一次启动失败的原因。</summary>
        public string? Failure { get; set; }

        /// <summary>启动过程是否仍在进行；进程已退出时不再视为启动中。</summary>
        public bool IsLaunching => IsConnecting || ProcessId is { } id && IsProcessRunning(id);

        /// <summary>进程是否仍在运行。</summary>
        private static bool IsProcessRunning(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return !process.HasExited;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }
    }
}
