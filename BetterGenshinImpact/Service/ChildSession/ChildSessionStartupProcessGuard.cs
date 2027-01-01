using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace BetterGenshinImpact.Service.ChildSession;

/// <summary>
/// 桌面分身子会话的启动项进程守卫。
/// 子会话是一次完整登录，Windows 会按当前用户的启动项把开机自启动软件再启动一遍；
/// 其中带全局输入（如 G HUB 的虚拟键盘）的软件会让同一次物理按键在两个会话各触发一次。
/// 主程序在桌面分身登录完成后，于登录阶段按启动项的精确可执行文件路径结束子会话内自动启动的进程树；
/// 每个启动项本轮登录最多结束 2 次，达到上限后不再处理，保证用户手动启动时一定可以打开。
/// 守卫运行在主程序而不是子会话后台进程里，保证只打开分身窗口、不启动游戏时也会生效。
/// 只处理常规 Run 启动项和启动文件夹；不处理 RunOnce、计划任务、服务，以及批处理、脚本等非 exe 启动项。
/// </summary>
internal sealed class ChildSessionStartupProcessGuard : IDisposable
{
    /// <summary>每个启动项在本轮登录中最多被清理的扫描轮次，超过后视为用户手动启动而保留。</summary>
    internal const int MaxKillsPerStartupItem = 2;

    /// <summary>当前用户和本机常规开机启动项所在的注册表路径。</summary>
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>任务管理器保存启动项启用状态的注册表根路径。</summary>
    private const string StartupApprovedKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    /// <summary>桌面分身登录完成后看护自动启动进程的时长，覆盖登录阶段较晚启动的启动项。</summary>
    private static readonly TimeSpan GuardDuration = TimeSpan.FromMinutes(3);

    /// <summary>扫描子会话内启动项进程的间隔。</summary>
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(1);

    /// <summary>日志记录器。</summary>
    private readonly ILogger<ChildSessionStartupProcessGuard> _logger;

    /// <summary>保护当前看护任务切换的锁。</summary>
    private readonly object _gate = new();

    /// <summary>当前看护任务的取消源，没有看护任务时为 null。</summary>
    private CancellationTokenSource? _watchCancellation;

    /// <summary>当前已经完成登录并开始看护的子会话 ID。</summary>
    private uint? _guardedSessionId;

    /// <summary>当前子会话是否已经按一次登录生命周期启动过看护，用于在重连时保留清理预算。</summary>
    private bool _guardStartedForCurrentSession;

    /// <summary>当前看护轮次；每次开始或清理一轮时递增，用于阻止并发注销清除新会话的守卫状态。</summary>
    private long _guardRound;

    /// <summary>服务是否已经释放。</summary>
    private bool _disposed;

    /// <summary>创建子会话启动项进程守卫。</summary>
    public ChildSessionStartupProcessGuard(ILogger<ChildSessionStartupProcessGuard> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// RDP 建立连接前判断本次连接是否开启了新的子会话生命周期。
    /// 同一存活子会话的重连保留已用清理次数和截止时间；没有子会话或会话被替换时才重置。
    /// </summary>
    /// <param name="existingSessionId">建立连接前已经存在的子会话 ID；没有时为 null。</param>
    public void PrepareConnection(uint? existingSessionId)
    {
        lock (_gate)
        {
            if (_disposed
                || ShouldPreserveGuardState(
                    _guardedSessionId,
                    _guardStartedForCurrentSession,
                    existingSessionId))
            {
                return;
            }

            _watchCancellation?.Cancel();
            _watchCancellation = null;
            _guardedSessionId = existingSessionId;
            _guardStartedForCurrentSession = false;
            _guardRound++;
        }
    }

    /// <summary>
    /// 主程序重启后接回已经完成登录的存活会话时，将该会话标记为无需再次看护，
    /// 避免重新结束用户此前手动打开的软件。
    /// </summary>
    /// <param name="sessionId">已经完成登录并被接回的子会话 ID。</param>
    public void MarkSessionAdopted(uint sessionId)
    {
        lock (_gate)
        {
            if (_disposed || sessionId == 0)
            {
                return;
            }

            _watchCancellation?.Cancel();
            _watchCancellation = null;
            _guardedSessionId = sessionId;
            _guardStartedForCurrentSession = true;
            _guardRound++;
        }
    }

    /// <summary>
    /// 桌面分身登录完成后，开始看护指定子会话内的启动项进程。
    /// 同一存活子会话的 RDP 重连沿用本轮清理次数和截止时间；新的登录生命周期才会重置。
    /// </summary>
    /// <param name="childSessionId">需要看护的子会话 ID。</param>
    public void BeginGuard(uint childSessionId)
    {
        var mainSessionId = Process.GetCurrentProcess().SessionId;
        if (_disposed || childSessionId == 0 || (int)childSessionId == mainSessionId)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed
                || ShouldPreserveGuardState(
                    _guardedSessionId,
                    _guardStartedForCurrentSession,
                    childSessionId))
            {
                return;
            }

            _watchCancellation?.Cancel();
            _watchCancellation = null;
            _guardedSessionId = childSessionId;
            _guardStartedForCurrentSession = true;
            _guardRound++;

            var cancellation = new CancellationTokenSource();
            _watchCancellation = cancellation;
            _ = Task.Run(
                () => WatchAsync(
                    (int)childSessionId,
                    mainSessionId,
                    cancellation.Token),
                CancellationToken.None);
        }
    }

    /// <summary>获取当前看护轮次，供异步注销在完成时确认没有清理后来新建的会话状态。</summary>
    public long CaptureGuardRound()
    {
        lock (_gate)
        {
            return _guardRound;
        }
    }

    /// <summary>停止当前看护任务，但保留本轮登录已经使用的清理次数和截止时间。</summary>
    public void StopGuard()
    {
        lock (_gate)
        {
            _watchCancellation?.Cancel();
            _watchCancellation = null;
        }
    }

    /// <summary>
    /// 确认子会话已经结束，停止看护并清除本轮登录状态，即使下一次复用相同会话 ID 也会重新开始。
    /// 传入看护轮次时，仅在当前轮次仍相同时清理，避免旧注销清除并发建立的新会话状态。
    /// </summary>
    /// <param name="expectedGuardRound">注销开始前捕获的看护轮次；为 null 时无条件清理。</param>
    public void EndSession(long? expectedGuardRound = null)
    {
        lock (_gate)
        {
            if (expectedGuardRound is { } expected && _guardRound != expected)
            {
                return;
            }

            _watchCancellation?.Cancel();
            _watchCancellation = null;
            _guardedSessionId = null;
            _guardStartedForCurrentSession = false;
            _guardRound++;
        }
    }

    /// <summary>释放服务并停止看护。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopGuard();
    }

    /// <summary>在登录阶段按固定间隔扫描并清理子会话内的自动启动进程。</summary>
    private async Task WatchAsync(
        int childSessionId,
        int mainSessionId,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)GuardDuration.TotalMilliseconds;
        try
        {
            var startupExecutablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectStartupExecutablePaths(startupExecutablePaths);
            if (cancellationToken.IsCancellationRequested
                || startupExecutablePaths.Count == 0
                || Environment.TickCount64 >= deadline)
            {
                return;
            }

            var killCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            _logger.LogDebug(
                "桌面分身：启动项守卫已载入 {Count} 个可执行文件，每个启动项最多清理 {MaxKills} 轮，之后保留给手动启动",
                startupExecutablePaths.Count,
                MaxKillsPerStartupItem);
            while (!cancellationToken.IsCancellationRequested && Environment.TickCount64 < deadline)
            {
                StopStartupProcesses(
                    childSessionId,
                    mainSessionId,
                    startupExecutablePaths,
                    killCounts,
                    cancellationToken);
                await Task.Delay(ScanInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 桌面分身关闭、注销或重新登录时取消看护。
        }
    }

    /// <summary>按扫描轮次结束子会话内与启动项路径匹配的进程，不触碰主会话进程。</summary>
    private void StopStartupProcesses(
        int childSessionId,
        int mainSessionId,
        HashSet<string> startupExecutablePaths,
        Dictionary<string, int> killCounts,
        CancellationToken cancellationToken)
    {
        foreach (var executablePath in startupExecutablePaths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (!CanKillStartupItem(executablePath, killCounts))
            {
                continue;
            }

            var processName = Path.GetFileNameWithoutExtension(executablePath);
            var terminatedProcessIds = new List<int>();
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    var terminated = false;
                    try
                    {
                        var processPath = process.MainModule?.FileName;
                        if (!ShouldTerminateStartupProcess(
                                process.SessionId,
                                childSessionId,
                                mainSessionId,
                                process.Id,
                                Environment.ProcessId,
                                processPath,
                                executablePath))
                        {
                            continue;
                        }

                        // 连同子进程一起结束，例如 G HUB 托盘拉起的 agent。
                        process.Kill(entireProcessTree: true);
                        terminated = true;
                    }
                    catch (AggregateException exception)
                    {
                        // 部分后代进程结束失败时，根进程可能已经退出；仍计入本轮清理次数，避免重试突破上限。
                        terminated = HasExitedAfterKillFailure(process);
                        _logger.LogDebug(exception, "桌面分身：清理子会话启动项进程树 {ProcessName} 时部分进程结束失败", processName);
                    }
                    catch (Exception exception) when (exception is InvalidOperationException
                                                          or Win32Exception
                                                          or NotSupportedException
                                                          or IOException
                                                          or UnauthorizedAccessException
                                                          or ArgumentException)
                    {
                        // 进程可能刚好退出或路径不可读；下一轮看护会再次检查，不影响游戏后台进程。
                        _logger.LogDebug(exception, "桌面分身：清理子会话启动项进程 {ProcessName} 失败", processName);
                    }

                    if (terminated)
                    {
                        terminatedProcessIds.Add(process.Id);
                    }
                }
            }

            if (terminatedProcessIds.Count > 0)
            {
                var killCount = RecordStartupItemKill(
                    executablePath,
                    killCounts,
                    terminatedProcessIds.Count);
                _logger.LogDebug(
                    "桌面分身：已结束子会话内自动启动的 {ProcessName} 共 {ProcessCount} 个进程（PID {ProcessIds}），该启动项第 {KillCount} 轮清理；最多清理 {MaxKills} 轮，之后保留给手动启动",
                    processName,
                    terminatedProcessIds.Count,
                    string.Join(", ", terminatedProcessIds),
                    killCount,
                    MaxKillsPerStartupItem);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>判断进程树清理抛出异常后根进程是否已经退出。</summary>
    private static bool HasExitedAfterKillFailure(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>判断本次连接是否属于已经启动过看护的同一存活子会话。</summary>
    internal static bool ShouldPreserveGuardState(
        uint? guardedSessionId,
        bool guardStartedForCurrentSession,
        uint? existingSessionId)
    {
        return guardStartedForCurrentSession
               && existingSessionId is { } sessionId
               && guardedSessionId == sessionId;
    }

    /// <summary>判断指定子会话是否已经被标记为本轮登录无需再次看护。</summary>
    internal bool IsSessionGuardStarted(uint sessionId)
    {
        lock (_gate)
        {
            return _guardedSessionId == sessionId && _guardStartedForCurrentSession;
        }
    }

    /// <summary>判断启动项本轮登录是否还有清理轮次；达到上限后视为用户手动启动，不再处理。</summary>
    internal static bool CanKillStartupItem(
        string executablePath,
        IReadOnlyDictionary<string, int> killCounts)
    {
        return !killCounts.TryGetValue(executablePath, out var count) || count < MaxKillsPerStartupItem;
    }

    /// <summary>
    /// 记录一轮扫描中的成功清理，返回该启动项本轮登录累计清理轮次。
    /// 同一轮扫描结束时多个进程只计一次。
    /// </summary>
    internal static int RecordStartupItemKill(
        string executablePath,
        Dictionary<string, int> killCounts,
        int terminatedProcessCount = 1)
    {
        if (terminatedProcessCount <= 0)
        {
            return killCounts.TryGetValue(executablePath, out var current) ? current : 0;
        }

        var count = killCounts.TryGetValue(executablePath, out var existing) ? existing : 0;
        count++;
        killCounts[executablePath] = count;
        return count;
    }

    /// <summary>读取注册表 Run 与用户、公共启动文件夹中已启用项目的可执行文件完整路径。</summary>
    private void CollectStartupExecutablePaths(HashSet<string> startupExecutablePaths)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                CollectRegistryRunTargets(hive, view, startupExecutablePaths);
            }
        }

        CollectStartupFolderTargets(
            RegistryHive.CurrentUser,
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            startupExecutablePaths);
        CollectStartupFolderTargets(
            RegistryHive.LocalMachine,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            startupExecutablePaths);
    }

    /// <summary>读取一个注册表 Run 键下已启用项目的命令并解析可执行文件路径。</summary>
    private void CollectRegistryRunTargets(
        RegistryHive hive,
        RegistryView view,
        HashSet<string> startupExecutablePaths)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var runKey = baseKey.OpenSubKey(RunKeyPath);
            if (runKey is null)
            {
                return;
            }

            var approvedKeyPath = hive == RegistryHive.LocalMachine && view == RegistryView.Registry32
                ? StartupApprovedKeyPath + @"\Run32"
                : StartupApprovedKeyPath + @"\Run";
            foreach (var valueName in runKey.GetValueNames())
            {
                if (!IsStartupItemEnabled(hive, approvedKeyPath, valueName))
                {
                    continue;
                }

                if (runKey.GetValue(valueName) is string command)
                {
                    AddExecutablePath(TryParseExecutablePath(command), startupExecutablePaths);
                }
            }
        }
        catch (Exception exception) when (exception is SecurityException
                                              or UnauthorizedAccessException
                                              or IOException)
        {
            _logger.LogDebug(exception, "桌面分身：读取启动项注册表失败 {Hive}\\{KeyPath}", hive, RunKeyPath);
        }
    }

    /// <summary>读取一个启动文件夹中已启用项目的 exe 与快捷方式并解析目标可执行文件路径。</summary>
    private void CollectStartupFolderTargets(
        RegistryHive hive,
        string folder,
        HashSet<string> startupExecutablePaths)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (!IsStartupItemEnabled(
                        hive,
                        StartupApprovedKeyPath + @"\StartupFolder",
                        Path.GetFileName(file)))
                {
                    continue;
                }

                var extension = Path.GetExtension(file);
                if (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    AddExecutablePath(file, startupExecutablePaths);
                }
                else if (string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    AddExecutablePath(TryResolveShortcutTarget(file), startupExecutablePaths);
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or SecurityException)
        {
            _logger.LogDebug(exception, "桌面分身：读取启动文件夹失败 {Folder}", folder);
        }
    }

    /// <summary>读取任务管理器的启用状态；没有状态值或读取失败时按启用处理。</summary>
    private bool IsStartupItemEnabled(RegistryHive hive, string approvedKeyPath, string valueName)
    {
        try
        {
            var view = Environment.Is64BitOperatingSystem
                ? RegistryView.Registry64
                : RegistryView.Registry32;
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var approvedKey = baseKey.OpenSubKey(approvedKeyPath);
            return IsEnabledByStartupApproval(approvedKey?.GetValue(valueName) as byte[]);
        }
        catch (Exception exception) when (exception is SecurityException
                                              or UnauthorizedAccessException
                                              or IOException)
        {
            _logger.LogDebug(
                exception,
                "桌面分身：读取启动项启用状态失败 {Hive}\\{KeyPath}\\{ValueName}",
                hive,
                approvedKeyPath,
                valueName);
            return true;
        }
    }

    /// <summary>根据任务管理器的 StartupApproved 状态数据判断启动项是否启用。</summary>
    internal static bool IsEnabledByStartupApproval(byte[]? approvalState)
    {
        return approvalState is not { Length: > 0 } || (approvalState[0] & 1) == 0;
    }

    /// <summary>把可执行文件路径加入目标集合，跳过系统目录与 BetterGI 自身。</summary>
    private void AddExecutablePath(string? executablePath, HashSet<string> startupExecutablePaths)
    {
        var targetPath = GetStartupTargetPath(
            executablePath,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.ProcessPath);
        if (targetPath is not null)
        {
            startupExecutablePaths.Add(targetPath);
        }
    }

    /// <summary>规范化启动项可执行文件路径，跳过非 exe、系统目录与指定排除的可执行文件。</summary>
    internal static string? GetStartupTargetPath(
        string? executablePath,
        string? windowsDirectory,
        string? excludedExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)
            || !executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(executablePath);
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException
                                              or SecurityException)
        {
            return null;
        }

        // 系统目录中的启动项多为系统组件，不属于会导致重复输入的用户软件。
        if (!string.IsNullOrWhiteSpace(windowsDirectory))
        {
            try
            {
                var windowsRoot = Path.GetFullPath(windowsDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(windowsRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or NotSupportedException
                                                  or PathTooLongException
                                                  or SecurityException)
            {
                // 系统目录不可解析时仍按完整路径匹配，不影响后续过滤。
            }
        }

        if (!string.IsNullOrWhiteSpace(excludedExecutablePath))
        {
            try
            {
                if (string.Equals(
                        Path.GetFullPath(excludedExecutablePath),
                        fullPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or NotSupportedException
                                                  or PathTooLongException
                                                  or SecurityException)
            {
                // 排除路径不可解析时仍按完整路径匹配。
            }
        }

        return fullPath;
    }

    /// <summary>判断进程是否属于当前子会话、路径与启动项完全一致且不是主会话或当前进程。</summary>
    internal static bool ShouldTerminateStartupProcess(
        int processSessionId,
        int targetSessionId,
        int mainSessionId,
        int processId,
        int currentProcessId,
        string? processPath,
        string executablePath)
    {
        if (targetSessionId == mainSessionId
            || processSessionId != targetSessionId
            || processSessionId == mainSessionId
            || processId == currentProcessId
            || string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(processPath),
                executablePath,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException
                                              or SecurityException)
        {
            return false;
        }
    }

    /// <summary>从启动命令中解析可执行文件路径，支持带引号、无引号带空格和带参数的命令。</summary>
    internal static string? TryParseExecutablePath(string commandLine)
    {
        var expanded = Environment.ExpandEnvironmentVariables(commandLine).Trim();
        if (expanded.Length == 0)
        {
            return null;
        }

        string candidate;
        if (expanded[0] == '"')
        {
            var closingQuote = expanded.IndexOf('"', 1);
            candidate = closingQuote > 1 ? expanded[1..closingQuote] : expanded.Trim('"');
        }
        else
        {
            // 无引号时截到 .exe 结尾，避免 "C:\Program Files\..." 被第一个空格截断。
            var exeEnd = FindExecutableFileEnd(expanded);
            if (exeEnd >= 0)
            {
                candidate = expanded[..exeEnd];
            }
            else
            {
                var spaceIndex = expanded.IndexOf(' ');
                candidate = spaceIndex > 0 ? expanded[..spaceIndex] : expanded;
            }
        }

        return candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(candidate)
            ? candidate
            : null;
    }

    /// <summary>查找无引号命令中完整可执行文件后缀的结束位置，跳过目录名里的 .exe。</summary>
    private static int FindExecutableFileEnd(string commandLine)
    {
        var searchIndex = 0;
        while (searchIndex < commandLine.Length)
        {
            var exeIndex = commandLine.IndexOf(".exe", searchIndex, StringComparison.OrdinalIgnoreCase);
            if (exeIndex < 0)
            {
                return -1;
            }

            var end = exeIndex + 4;
            if (end == commandLine.Length || char.IsWhiteSpace(commandLine[end]))
            {
                return end;
            }

            searchIndex = end;
        }

        return -1;
    }

    /// <summary>通过 WScript.Shell 解析 .lnk 快捷方式的目标可执行文件路径。</summary>
    private static string? TryResolveShortcutTarget(string shortcutPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return null;
            }

            dynamic shellObject = shell;
            shortcut = shellObject.CreateShortcut(shortcutPath);
            dynamic shortcutObject = shortcut;
            string targetPath = shortcutObject.TargetPath;
            return string.IsNullOrWhiteSpace(targetPath) ? null : targetPath;
        }
        catch (Exception exception) when (exception is COMException
                                              or InvalidCastException
                                              or UnauthorizedAccessException
                                              or IOException
                                              or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
            {
                _ = Marshal.FinalReleaseComObject(shortcut);
            }

            if (shell is not null && Marshal.IsComObject(shell))
            {
                _ = Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
