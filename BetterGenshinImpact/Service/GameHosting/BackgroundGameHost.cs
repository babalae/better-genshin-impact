using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Instance.MessageHandlers;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Logging;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 后台进程的主体：执行主程序发来的操作，上报游戏状态，跟随主程序更新设置。
/// 主程序不在时做完手上的计划，等待一段时间后自己退出，见 Docs/design/account-first.md 第 3 节。
/// </summary>
internal sealed class BackgroundGameHost(RootProcessClient client, GameReporter reporter, GameEntryService entry,
    GameRuntimeService runtime, WebPageRuntimeProvider webPage, IPuloniaTaskService tasks, Lazy<ExternalOperationRegistry> operations, IAccountConfigService configs,
    LogForwarder logs, InstanceBootstrap bootstrap, IServiceProvider services, ILogger<BackgroundGameHost> logger) : BackgroundService, IBackgroundRequestHandler
{
    /// <summary>
    /// 打开游戏并等到进入，参数为进入前要换成的账号 ID，不需要换时为 null；只供主程序使用，不属于对外操作。
    /// </summary>
    internal const string OpenOperation = "game.open";

    /// <summary>
    /// 提交一次计划运行，参数为 <see cref="RunSubmission"/>；接受后立即返回。
    /// </summary>
    internal const string RunOperation = "game.run";

    /// <summary>
    /// 等一次运行结束，参数为运行 ID，返回 <see cref="PuloniaRunResult"/>。
    /// </summary>
    internal const string WaitRunOperation = "game.waitRun";

    /// <summary>
    /// 停止一次运行，参数为运行 ID，不等它退出。
    /// </summary>
    internal const string CancelRunOperation = "game.cancelRun";

    /// <summary>
    /// 开始执行旧调度器的配置组，参数为 <see cref="ScriptGroupRunRequest"/>。
    /// </summary>
    internal const string RunScriptGroupsOperation = "game.runScriptGroups";

    /// <summary>
    /// 把网页版云原神的视频流画面交给主程序直接读取，参数为主程序的进程标识，返回共享内存在主程序中的句柄；没有视频流时为 0。
    /// </summary>
    internal const string ShareVideoOperation = "game.shareVideo";

    /// <summary>
    /// 操作是否会让账号开始做事。主程序发出前先保存设置，后台进程执行前先重新读取，用户刚改的设置才能立即生效。
    /// </summary>
    /// <param name="operation">操作 ID</param>
    internal static bool IsStartOperation(string operation)
        => operation is RunOperation or RunScriptGroupsOperation or SoloTaskOperations.StartId;

    /// <summary>
    /// 主程序不在且没有任务时，等待多久退出。
    /// </summary>
    private static readonly TimeSpan OrphanTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 检查是否需要退出的间隔。
    /// </summary>
    private static readonly TimeSpan OrphanCheckInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 主程序已更新设置，等任务结束后重新读取；1 表示需要。
    /// </summary>
    private int _isReloadPending;

    /// <summary>
    /// 曾经连接过主程序；重新连接时要补上断开期间的设置变化。
    /// </summary>
    private bool _hasConnected;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        reporter.Changed += OnReportChanged;
        client.Connected += OnConnected;
        if (client.IsConnected)
        {
            OnConnected();
        }

        ExternalDispatch.RunInBackground(logger, "转发日志", () => logs.ForwardAsync(stoppingToken));
        ExternalDispatch.RunInBackground(logger, "准备任务运行环境", PrepareAsync);

        var orphanedSince = DateTimeOffset.UtcNow;
        try
        {
            while (true)
            {
                await Task.Delay(OrphanCheckInterval, stoppingToken).ConfigureAwait(false);
                if (client.IsConnected || reporter.Current is { Activity: not null } or { QueuedRuns: > 0 })
                {
                    orphanedSince = DateTimeOffset.UtcNow;
                }
                else if (DateTimeOffset.UtcNow - orphanedSince >= OrphanTimeout)
                {
                    logger.LogInformation("BetterGI 主程序没有运行，后台进程退出");
                    await ExitAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 软件退出
        }
    }

    /// <summary>
    /// 提前准备打开游戏后马上要用的能力，与打开游戏同时进行。
    /// </summary>
    private async Task PrepareAsync()
    {
        if (bootstrap.Context.InstanceType == BetterGiInstanceType.ChildSession)
        {
            // 桌面分身是独立的 Windows 会话，主程序收不到其中的按键；创建快捷键页的视图模型时注册
            await ExternalDispatch.OnUiAsync(services.GetRequiredService<HotKeyPageViewModel>).ConfigureAwait(false);
        }

        await services.GetRequiredService<IInferenceModelDiagnostics>().PreheatOcrAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        reporter.Changed -= OnReportChanged;
        client.Connected -= OnConnected;

        // 告诉主程序这是正常退出，不是失去连接
        await ReportAsync(reporter.Current with { IsExiting = true }).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<InvokeResponse> InvokeAsync(InvokeRequest request, CancellationToken ct)
    {
        // 设置变化的通知可能比开始的请求晚到，所以这里自己读取；正在做其他任务时等它做完再读
        if (IsStartOperation(request.Operation) && reporter.Current is not { Activity: not null })
        {
            await configs.ReloadAsync().ConfigureAwait(false);
        }

        if (request.Operation == OpenOperation)
        {
            // 网页版云原神需要登录或排队时一直等待，进度由状态上报
            await entry.OpenAsync(JsonSerializer.Deserialize<string?>(request.Arguments, ExternalAccessJson.WriteOptions), ct).ConfigureAwait(false);
            return new InvokeResponse();
        }

        if (request.Operation == RunOperation)
        {
            var submission = JsonSerializer.Deserialize<RunSubmission>(request.Arguments, ExternalAccessJson.WriteOptions)!;
            await tasks.EnqueueAsync(submission.Request, submission.Context, submission.ReadPlan(), ct).ConfigureAwait(false);
            return new InvokeResponse();
        }

        if (request.Operation == WaitRunOperation)
        {
            var run = await tasks.WaitForCompletionAsync(ReadRunId(request), ct).ConfigureAwait(false);
            return new InvokeResponse
            {
                Result = JsonSerializer.Serialize(new PuloniaRunResult(run.Status, run.Message), ExternalAccessJson.WriteOptions)
            };
        }

        if (request.Operation == CancelRunOperation)
        {
            await tasks.RequestCancelAsync(ReadRunId(request), ct).ConfigureAwait(false);
            return new InvokeResponse();
        }

        if (request.Operation == RunScriptGroupsOperation)
        {
            StartScriptGroups(JsonSerializer.Deserialize<ScriptGroupRunRequest>(request.Arguments, ExternalAccessJson.WriteOptions)!);
            return new InvokeResponse();
        }

        if (request.Operation == ShareVideoOperation)
        {
            var processId = JsonSerializer.Deserialize<int>(request.Arguments, ExternalAccessJson.WriteOptions);
            long section = await ExternalDispatch.OnUiAsync(() => webPage.ShareVideo(processId)).ConfigureAwait(false);
            return new InvokeResponse { Result = JsonSerializer.Serialize(section, ExternalAccessJson.WriteOptions) };
        }

        var arguments = JsonNode.Parse(request.Arguments) as JsonObject ?? [];
        return await operations.Value.InvokeAsync(request.Operation, arguments, new ExternalAccount(bootstrap.Context.AccountId!), ct).ConfigureAwait(false) switch
        {
            null => new InvokeResponse(),
            ExternalImage image => new InvokeResponse
            {
                Image = image.Bytes, ImageType = image.ContentType, ImageDescription = image.Description
            },
            var result => new InvokeResponse { Result = JsonSerializer.Serialize(result, result.GetType(), ExternalAccessJson.WriteOptions) }
        };
    }

    /// <summary>
    /// 读取参数中的运行 ID。
    /// </summary>
    private static string ReadRunId(InvokeRequest request) => JsonSerializer.Deserialize<string>(request.Arguments, ExternalAccessJson.WriteOptions)!;

    /// <summary>
    /// 开始执行配置组，进度由状态上报。
    /// </summary>
    private void StartScriptGroups(ScriptGroupRunRequest request)
    {
        if (reporter.Current is { Activity: not null } or { QueuedRuns: > 0 })
        {
            throw new ExternalAccessException(ExternalErrorCodes.OperationFailed, "正在做其他任务，请先停止。");
        }

        var runner = services.GetRequiredService<ScriptGroupRunner>();
        var groups = runner.ReadAll();
        var selected = request.Names.Select(name => groups.FirstOrDefault(group => group.Name == name)).OfType<ScriptGroup>().ToList();
        if (selected.Count == 0)
        {
            throw new ExternalAccessException(ExternalErrorCodes.OperationFailed, "没有找到要执行的配置组。");
        }

        ExternalDispatch.RunInBackground(logger, "执行配置组", () => runner.RunAsync(selected, request.Loop));
    }

    /// <inheritdoc />
    public Task SetWindowVisibleAsync(bool isVisible)
        => ExternalDispatch.OnUiAsync(isVisible ? webPage.ShowHostForInteraction : webPage.HideHost);

    /// <inheritdoc />
    public void OnSettingsChanged()
    {
        Interlocked.Exchange(ref _isReloadPending, 1);
        ReloadWhenIdle();
    }

    /// <inheritdoc />
    public Task ExitAsync() => ExternalDispatch.OnUiAsync(async () =>
    {
        // 桌面分身里的游戏不在这里关闭，由主程序注销分身时一并结束
        if (bootstrap.Context.IsWebView)
        {
            await runtime.CloseGameAsync();
        }

        // 没有打开网页版云原神时由这里结束进程；关闭网页版云原神时进程已经开始退出，重复调用不起作用
        RootProcessClient.ShutdownApplication();
    });

    /// <summary>
    /// 连接主程序后立即上报一次；重新连接时补读设置。
    /// </summary>
    private void OnConnected()
    {
        if (_hasConnected)
        {
            OnSettingsChanged();
        }

        _hasConnected = true;
        _ = ReportAsync(reporter.Current);
    }

    /// <summary>
    /// 状态变化后上报；任务做完时应用等待中的设置。
    /// </summary>
    private void OnReportChanged()
    {
        _ = ReportAsync(reporter.Current);
        ReloadWhenIdle();
    }

    /// <summary>
    /// 没有任务时重新读取设置；任务使用自己开始时的设置，中途不改变。
    /// </summary>
    private void ReloadWhenIdle()
    {
        if (reporter.Current is { Activity: not null } || Interlocked.Exchange(ref _isReloadPending, 0) == 0)
        {
            return;
        }

        ExternalDispatch.RunInBackground(logger, "重新读取设置", configs.ReloadAsync);
    }

    /// <summary>
    /// 上报状态；没有连接主程序时忽略，连接后会再次上报。
    /// </summary>
    private async Task ReportAsync(GameReport report)
    {
        if (!client.IsConnected)
        {
            return;
        }

        try
        {
            await client.ReportAsync(report).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "上报游戏状态失败，重新连接后再次上报");
        }
    }
}
