using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Instance.MessageHandlers;

namespace BetterGenshinImpact.Service.Instance;

/// <summary>
/// 启动时决定当前进程的角色：带 <c>--instance</c> 的是主程序启动的后台进程；
/// 其余由最先启动的成为主程序，再次启动的把命令行转交给它后退出。
/// </summary>
public sealed class InstanceBootstrap : IDisposable
{
    /// <summary>
    /// 等待主程序响应或旧进程退出的上限。
    /// </summary>
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 连接主程序的重试间隔：主程序可能正在启动或退出。
    /// </summary>
    private static readonly TimeSpan[] ForwardRetryDelays =
        [TimeSpan.Zero, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500)];

    /// <summary>
    /// 后台进程的互斥体，进程存活期间一直持有，进程退出时由系统释放。
    /// 静态字段防止被 GC 回收；由启动线程（UI 线程）获取，线程一直存活
    /// </summary>
    private static Mutex? _backgroundProcessMutex;

    /// <summary>
    /// 主程序独占的首个命名管道，由通信服务取走。
    /// </summary>
    private NamedPipeServerStream? _firstServer;

    /// <summary>
    /// 记录当前进程的角色。
    /// </summary>
    private InstanceBootstrap(InstanceContext context, NamedPipeServerStream? firstServer)
    {
        Context = context;
        _firstServer = firstServer;
    }

    /// <summary>
    /// 当前进程的启动结果。
    /// </summary>
    public static InstanceBootstrap Current { get; private set; } = null!;

    /// <summary>
    /// 是否为没有界面的后台进程；还没有确定角色时（单元测试）为 false。
    /// </summary>
    public static bool IsBackgroundProcess => Current is { Context.IsRoot: false };

    /// <summary>
    /// 当前进程的角色。
    /// </summary>
    public InstanceContext Context { get; }

    /// <summary>
    /// 决定当前进程的角色；命令行已经转交给主程序时直接退出进程。
    /// </summary>
    internal static void Initialize()
    {
        if (Current is not null)
        {
            return;
        }

        var options = CommandLineOptions.Instance;
        var pipeName = InstancePipeNames.ForCurrentUser();
        if (options.HasExplicitInstanceType)
        {
            Current = new InstanceBootstrap(
                new InstanceContext(options.InstanceType, pipeName, rootSessionId: null, AcquireAccount(options)), firstServer: null);
            return;
        }

        WaitForRestartSource(options.RestartFromProcessId);
        try
        {
            var firstServer = InstancePipeFactory.CreateServer(pipeName, firstPipeInstance: true);
            using var process = Process.GetCurrentProcess();
            Current = new InstanceBootstrap(
                new InstanceContext(BetterGiInstanceType.Primary, pipeName, process.SessionId), firstServer);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 主程序已经在运行，包括从桌面分身里再次双击程序
            var isForwarded = ForwardToRootAsync(pipeName).GetAwaiter().GetResult();
            Environment.Exit(isForwarded ? 0 : 0xFFFF);
            throw new InvalidOperationException("启动请求已经交给正在运行的 BetterGI。");
        }
    }

    /// <summary>
    /// 取得后台进程所属的账号，并确认同一个账号没有重复启动。没有账号或重复启动时退出进程：
    /// 后台进程只由主程序启动，这里不提示用户。
    /// </summary>
    private static string AcquireAccount(CommandLineOptions options)
    {
        if (options.InstanceAccountId is not { Length: > 0 } accountId)
        {
            Trace.TraceError("后台进程缺少参数 {0}", CommandLineOptions.InstanceAccountArgument);
            Environment.Exit(0xFFFF);
            throw new InvalidOperationException("后台进程没有说明所属的账号。");
        }

        var mutex = new Mutex(initiallyOwned: false, GetMutexName(options.InstanceType, accountId));
        bool isAcquired;
        try
        {
            isAcquired = mutex.WaitOne(options.RestartFromProcessId is null ? TimeSpan.Zero : RestartTimeout);
        }
        catch (AbandonedMutexException)
        {
            // 旧进程没有释放就退出了，互斥体已归当前线程所有
            isAcquired = true;
        }

        if (!isAcquired)
        {
            Trace.TraceWarning("账号 {0} 的后台进程已在运行", accountId);
            Environment.Exit(0);
            throw new InvalidOperationException("这个账号的后台进程已在运行。");
        }

        _backgroundProcessMutex = mutex;
        return accountId;
    }

    /// <summary>
    /// 后台进程的互斥体名称。Local 命名空间只在同一个 Windows 会话内有效：
    /// 网页版云原神进程与主程序在同一个会话；桌面分身的会话里只有一个后台进程，与账号无关。
    /// </summary>
    /// <param name="instanceType">后台进程的种类</param>
    /// <param name="accountId">所属账号</param>
    internal static string GetMutexName(BetterGiInstanceType instanceType, string accountId)
        => instanceType == BetterGiInstanceType.ChildSession
            ? @"Local\BetterGI.ChildSession"
            : $@"Local\BetterGI.WebView.{accountId}";

    /// <summary>
    /// 主程序取走首个命名管道。
    /// </summary>
    internal NamedPipeServerStream? TakeFirstServer()
    {
        return Interlocked.Exchange(ref _firstServer, null);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Interlocked.Exchange(ref _firstServer, null)?.Dispose();
    }

    /// <summary>
    /// 应用内重启时等待旧进程退出。
    /// </summary>
    private static void WaitForRestartSource(int? restartFromProcessId)
    {
        if (restartFromProcessId is null || restartFromProcessId == Environment.ProcessId)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(restartFromProcessId.Value);
            if (!process.WaitForExit(RestartTimeout))
            {
                throw new TimeoutException(
                    $"等待旧 BetterGI 进程 {restartFromProcessId.Value} 退出超时。");
            }
        }
        catch (ArgumentException)
        {
            // 旧进程已经退出。
        }
    }

    /// <summary>
    /// 把当前命令行转交给正在运行的主程序。
    /// </summary>
    /// <param name="pipeName">主程序的管道名</param>
    /// <returns>是否已经转交</returns>
    private static async Task<bool> ForwardToRootAsync(string pipeName)
    {
        var request = InstanceIpcEnvelope.Request(InstanceOperations.Hello, new HelloRequest
        {
            InstanceType = BetterGiInstanceType.Primary,
            Arguments = Environment.GetCommandLineArgs()
        });
        foreach (var retryDelay in ForwardRetryDelays)
        {
            await Task.Delay(retryDelay).ConfigureAwait(false);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.WriteThrough);
                await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
                await InstanceIpcProtocol.WriteJsonAsync(client, request, timeout.Token).ConfigureAwait(false);
                if (await InstanceIpcProtocol.ReadFrameAsync(client, timeout.Token).ConfigureAwait(false) is { } frame
                    && InstanceIpcProtocol.ReadJson(frame) is { Success: true } response
                    && response.RequestId == request.RequestId)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                                  or TimeoutException or OperationCanceledException)
            {
                Trace.TraceWarning("连接 BetterGI 主程序失败，命名管道：{0}，原因：{1}", pipeName, exception.GetBaseException().Message);
            }
        }

        return false;
    }
}

/// <summary>
/// 创建只允许当前用户连接的命名管道。
/// </summary>
internal static class InstancePipeFactory
{
    internal static NamedPipeServerStream CreateServer(string pipeName, bool firstPipeInstance)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var ownerSid = identity.User
                       ?? throw new InvalidOperationException("无法取得当前 Windows 用户 SID。");
        var networkSid = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(ownerSid);
        security.AddAccessRule(new PipeAccessRule(
            networkSid,
            PipeAccessRights.FullControl,
            AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            ownerSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        var options = PipeOptions.Asynchronous | PipeOptions.WriteThrough;
        if (firstPipeInstance)
        {
            options |= PipeOptions.FirstPipeInstance;
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            options,
            inBufferSize: 16 * 1024,
            outBufferSize: 16 * 1024,
            security);
    }
}
