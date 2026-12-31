using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Patching;

/// <summary>
/// 本次启动没有加载补丁插件的原因。
/// </summary>
public enum PatchSafeModeReason
{
    /// <summary>
    /// 不在安全模式。
    /// </summary>
    None,

    /// <summary>
    /// 上次应用补丁后没有启动成功。
    /// </summary>
    StartupFailed,

    /// <summary>
    /// 命令行参数 --safe-mode。
    /// </summary>
    CommandLine,
}

/// <summary>
/// 本次启动中补丁插件的加载结果，以及启动成功的确认。由 <see cref="PatchPluginLoader"/> 在启动最早期创建，之后注册到依赖注入容器。
/// </summary>
/// <remarks>
/// 宿主内部类型，不承诺兼容，插件不要使用。
/// </remarks>
public sealed class PatchSession
{
    /// <summary>
    /// 主窗口加载完成后等待这么久没有崩溃，才认为启动成功。
    /// </summary>
    private static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 启动标记；不是主实例时为 null，只有主实例写入标记。
    /// </summary>
    private readonly PatchStartupGuard? _guard;

    /// <summary>
    /// 主窗口是否已加载完成。
    /// </summary>
    private volatile bool _mainWindowLoaded;

    /// <summary>
    /// 是否发生了致命异常：报告弹窗可能停留很久，期间不能再确认启动成功。
    /// </summary>
    private volatile bool _crashed;

    /// <summary>
    /// 创建加载结果。
    /// </summary>
    /// <param name="guard">启动标记，不是主实例时为 null。</param>
    /// <param name="loggers">加载期间使用的日志。</param>
    /// <param name="loads">已处理的补丁插件，包括失败的。</param>
    /// <param name="safeMode">安全模式的原因。</param>
    /// <param name="suspended">因安全模式没有加载的补丁插件。</param>
    internal PatchSession(PatchStartupGuard? guard, DeferredLoggerFactory loggers, IReadOnlyList<PatchPluginLoad> loads,
        PatchSafeModeReason safeMode = PatchSafeModeReason.None, IReadOnlyList<PluginManifest>? suspended = null)
    {
        _guard = guard;
        Loggers = loggers;
        Loads = loads;
        SafeMode = safeMode;
        Suspended = suspended ?? [];
    }

    /// <summary>
    /// 本次启动的加载结果。依赖注入容器创建之前（以及处理未捕获异常时）从这里取，其他地方通过构造函数注入。
    /// </summary>
    internal static PatchSession Current { get; set; } = new(null, new DeferredLoggerFactory(), []);

    /// <summary>
    /// 安全模式的原因，不在安全模式时为 <see cref="PatchSafeModeReason.None"/>。
    /// </summary>
    public PatchSafeModeReason SafeMode { get; }

    /// <summary>
    /// 因安全模式没有加载的补丁插件。
    /// </summary>
    public IReadOnlyList<PluginManifest> Suspended { get; }

    /// <summary>
    /// 是否由当前实例管理启动标记，即是否为主实例。
    /// </summary>
    public bool OwnsStartupGuard => _guard is not null;

    /// <summary>
    /// 加载期间使用的日志，主程序的日志创建后要接上。
    /// </summary>
    internal DeferredLoggerFactory Loggers { get; }

    /// <summary>
    /// 已处理的补丁插件，包括失败的。
    /// </summary>
    internal IReadOnlyList<PatchPluginLoad> Loads { get; }

    /// <summary>
    /// 正在生效的补丁插件，用于日志，如“leyline_tweaks 1.0.0”；没有时为空字符串。
    /// </summary>
    public string ActivePluginsText
        => string.Join("、", Loads.Where(l => l.Error is null).Select(l => $"{l.Manifest.Id} {l.Manifest.Version}"));

    /// <summary>
    /// 按插件目录查找加载结果；没有提前加载时返回 null。
    /// </summary>
    internal PatchPluginLoad? Find(string directory)
        => Loads.FirstOrDefault(l => string.Equals(l.Directory, directory, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 主窗口加载完成时调用：再等待一段时间没有崩溃，就确认启动成功。
    /// </summary>
    public async Task ConfirmStartupAsync()
    {
        _mainWindowLoaded = true;
        await Task.Delay(ConfirmDelay);
        ConfirmStarted();
    }

    /// <summary>
    /// 程序正常退出时调用。主窗口已经加载过，说明启动成功；启动失败后的退出不确认。
    /// </summary>
    public void OnExit()
    {
        if (_mainWindowLoaded)
        {
            ConfirmStarted();
        }
    }

    /// <summary>
    /// 发生致命异常、程序即将结束时调用：保留启动标记，下次启动进入安全模式。
    /// </summary>
    public void OnFatalError() => _crashed = true;

    /// <summary>
    /// 结束安全模式：下次启动照常加载补丁插件。
    /// </summary>
    public void EndSafeMode() => _guard?.Clear();

    /// <summary>
    /// 删除“正在启动”的标记。
    /// </summary>
    private void ConfirmStarted()
    {
        if (!_crashed)
        {
            _guard?.ConfirmStarted();
        }
    }
}
