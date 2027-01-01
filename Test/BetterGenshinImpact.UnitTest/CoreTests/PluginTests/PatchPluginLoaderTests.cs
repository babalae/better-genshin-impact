using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Patching;
using HarmonyLib;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.CoreTests.PluginTests;

/// <summary>
/// 补丁插件的加载与安全模式（Docs/design/patch-plugin.md 第 7、9 节）。
/// 每个测试在临时目录中生成真实的插件程序集，经完整的加载流程修改 <see cref="PatchTargets"/> 中的方法。
/// </summary>
public sealed class PatchPluginLoaderTests : IDisposable
{
    /// <summary>
    /// 本测试独占的临时目录。插件程序集加载后一直被占用，进程退出前删不掉，由系统清理。
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bettergi-patch-plugin-test-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// 加载流程写出的日志。
    /// </summary>
    private readonly RecordingLoggerFactory _logs = new();

    /// <summary>
    /// 本测试加载过的插件，结束时撤销补丁。
    /// </summary>
    private readonly List<string> _pluginIds = [];

    /// <summary>
    /// 创建临时目录。
    /// </summary>
    public PatchPluginLoaderTests() => Directory.CreateDirectory(PluginsDirectory);

    /// <summary>
    /// 插件目录。
    /// </summary>
    private string PluginsDirectory => Path.Combine(_root, "Plugins");

    /// <summary>
    /// 配置文件路径。
    /// </summary>
    private string ConfigPath => Path.Combine(_root, "User", "config.json");

    /// <summary>
    /// 启动标记路径。
    /// </summary>
    private string MarkerPath => Path.Combine(_root, "Data", "patch-startup.json");

    /// <summary>
    /// 撤销补丁，尽力删除临时目录。
    /// </summary>
    public void Dispose()
    {
        foreach (var id in _pluginIds)
        {
            new Harmony("plugin:" + id).UnpatchAll("plugin:" + id);
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 已加载的插件程序集被占用
        }
    }

    /// <summary>
    /// 只加载已启用的补丁插件，修改的方法和冲突记录在结果中；普通插件、未启用的插件不处理。
    /// </summary>
    [Fact]
    public void Run_AppliesEnabledPatchPlugins()
    {
        CreatePlugin("apply_a", nameof(PatchTargets.Shared), addend: 10);
        CreatePlugin("apply_b", nameof(PatchTargets.Shared), addend: 100);
        CreatePlugin("apply_off", nameof(PatchTargets.NotEnabled), addend: 1);
        CreatePlugin("apply_normal", nameof(PatchTargets.NotEnabled), addend: 1, patch: false);
        Enable("apply_a", "apply_b", "apply_normal", "missing");

        var session = Run();

        Assert.Equal(PatchSafeModeReason.None, session.SafeMode);
        Assert.Equal(["apply_a", "apply_b"], session.Loads.Select(l => l.Manifest.Id));
        Assert.All(session.Loads, l => Assert.Null(l.Error));
        Assert.Equal(111, PatchTargets.Shared());
        Assert.Equal(1, PatchTargets.NotEnabled());

        var method = Assert.Single(session.Loads[0].PatchedMethods);
        Assert.Equal("PatchTargets.Shared", method.Name);
        Assert.Equal(["apply_b"], method.OtherPlugins);
        Assert.Equal("apply_a 1.0.0、apply_b 1.0.0", session.ActivePluginsText);
        Assert.Same(session.Loads[0], session.Find(Path.Combine(PluginsDirectory, "apply_a")));
    }

    /// <summary>
    /// 一个插件的目标方法不存在时，它已经打上的补丁也撤销，其他插件不受影响。
    /// </summary>
    [Fact]
    public void Run_RollsBackFailedPluginOnly()
    {
        CreatePlugin("rollback_bad", nameof(PatchTargets.RollbackBad), addend: 10, extraTarget: "NoSuchMethod");
        CreatePlugin("rollback_good", nameof(PatchTargets.RollbackGood), addend: 10);
        Enable("rollback_bad", "rollback_good");

        var session = Run();

        var bad = session.Find(Path.Combine(PluginsDirectory, "rollback_bad"))!;
        Assert.Contains("NoSuchMethod", bad.Error);
        Assert.Empty(bad.PatchedMethods);
        Assert.Equal(1, PatchTargets.RollbackBad());
        Assert.Equal(11, PatchTargets.RollbackGood());
        Assert.Equal("rollback_good 1.0.0", session.ActivePluginsText);
    }

    /// <summary>
    /// 先应用的插件修改了调用方，后应用的插件修改它调用的小方法：小方法不能被内联到前者生成的替换方法中，两个补丁都要生效。
    /// </summary>
    [Fact]
    public void Run_AppliesPatchToMethodCalledByPatchedMethod()
    {
        // 测试程序集以 Debug 编译，其中的方法不会内联，因此另外生成一个目标程序集
        var targets = CreateOptimizedTargets();
        CreatePlugin("order_a", "Caller", addend: 10, targets: targets);
        CreatePlugin("order_b", "Callee", addend: 100, targets: targets);
        Enable("order_a", "order_b");

        var session = Run();

        Assert.All(session.Loads, l => Assert.Null(l.Error));
        Assert.Equal(111, targets.GetMethod("Caller")!.Invoke(null, null));
    }

    /// <summary>
    /// 异步方法实际修改的是状态机，显示时仍用原来的方法名。
    /// </summary>
    [Fact]
    public void CollectPatchedMethods_ShowsOriginalNameOfAsyncMethod()
    {
        CreatePlugin("async_target", nameof(PatchTargets.RunAsync), addend: null, moveNext: true);
        Enable("async_target");

        var load = Assert.Single(Run().Loads);

        Assert.Null(load.Error);
        Assert.Equal("PatchTargets.RunAsync", Assert.Single(load.PatchedMethods).Name);
    }

    /// <summary>
    /// 已启用插件的升级文件在加载前替换，加载的是新版本；未启用的留给 PluginManager 处理。
    /// </summary>
    [Fact]
    public void Run_AppliesPendingUpgradeBeforeLoading()
    {
        CreatePlugin("upgrade", nameof(PatchTargets.Upgraded), addend: 10);
        CreatePlugin("upgrade", nameof(PatchTargets.Upgraded), addend: 20, version: "2.0.0", pending: true);
        CreatePlugin("upgrade_off", nameof(PatchTargets.NotEnabled), addend: 1, pending: true);
        Enable("upgrade");

        var load = Assert.Single(Run().Loads);

        Assert.Equal("2.0.0", load.Manifest.Version);
        Assert.Equal(21, PatchTargets.Upgraded());
        Assert.False(Directory.Exists(Path.Combine(PluginsDirectory, ".pending", "upgrade")));
        Assert.True(Directory.Exists(Path.Combine(PluginsDirectory, ".pending", "upgrade_off")));
    }

    /// <summary>
    /// 旧版本有文件被占用时完整保留，升级留到下次；上次替换到一半时被关闭的，启动后恢复旧版本。
    /// </summary>
    [Fact]
    public void ApplyPending_KeepsInstalledVersionWhenInterrupted()
    {
        CreatePlugin("locked", nameof(PatchTargets.NotEnabled), addend: 10);
        CreatePlugin("locked", nameof(PatchTargets.NotEnabled), addend: 20, version: "2.0.0", pending: true);
        var target = Path.Combine(PluginsDirectory, "locked");
        var files = Directory.GetFiles(target).Order().ToArray();
        using (File.Open(Path.Combine(target, "plugin.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            PluginDirectory.ApplyPending(PluginsDirectory, NullLogger.Instance);
        }

        Assert.Equal(files, Directory.GetFiles(target).Order());
        Assert.Equal("1.0.0", PluginDirectory.ReadManifest(target).Manifest.Version);

        // 旧版本已经移走、新版本还没有就位时被关闭
        Directory.CreateDirectory(Path.Combine(PluginsDirectory, ".old"));
        Directory.Move(target, Path.Combine(PluginsDirectory, ".old", "locked"));
        PluginDirectory.ApplyPending(PluginsDirectory, NullLogger.Instance, _ => false);
        Assert.Equal(files, Directory.GetFiles(target).Order());

        // 没有占用后正常升级，不留下旧版本
        PluginDirectory.ApplyPending(PluginsDirectory, NullLogger.Instance);
        Assert.Equal("2.0.0", PluginDirectory.ReadManifest(target).Manifest.Version);
        Assert.Empty(Directory.GetDirectories(Path.Combine(PluginsDirectory, ".old")));
    }

    /// <summary>
    /// 不是主实例时不替换升级文件，也不写入启动标记。
    /// </summary>
    [Fact]
    public void Run_NonRootDoesNotTouchFiles()
    {
        CreatePlugin("child", nameof(PatchTargets.Child), addend: 10);
        CreatePlugin("child", nameof(PatchTargets.Child), addend: 20, version: "2.0.0", pending: true);
        Enable("child");

        var session = Run(isRoot: false);

        Assert.Equal("1.0.0", Assert.Single(session.Loads).Manifest.Version);
        Assert.False(session.OwnsStartupGuard);
        Assert.False(File.Exists(MarkerPath));
        Assert.True(Directory.Exists(Path.Combine(PluginsDirectory, ".pending", "child")));
    }

    /// <summary>
    /// 上次启动没有成功时进入安全模式并一直保持，用户结束安全模式后恢复加载。
    /// </summary>
    [Fact]
    public void Run_EntersSafeModeAfterFailedStartup()
    {
        CreatePlugin("safe", nameof(PatchTargets.Safe), addend: 10);
        Enable("safe");

        // 第一次启动写入标记，随后“崩溃”：主窗口没有加载，正常退出也不清除标记
        var first = Run();
        Assert.Contains("\"starting\"", File.ReadAllText(MarkerPath));
        Assert.Contains("safe 1.0.0", File.ReadAllText(MarkerPath));
        first.OnExit();
        new Harmony("plugin:safe").UnpatchAll("plugin:safe");

        // 第二次启动进入安全模式，不加载补丁插件
        var second = Run();
        Assert.Equal(PatchSafeModeReason.StartupFailed, second.SafeMode);
        Assert.Equal(["safe"], second.Suspended.Select(p => p.Id));
        Assert.Empty(second.Loads);
        Assert.Equal(1, PatchTargets.Safe());
        Assert.Contains("\"safe_mode\"", File.ReadAllText(MarkerPath));

        // 用户没有处理：主窗口加载、退出后仍保持安全模式，其他实例同样不加载
        _ = second.ConfirmStartupAsync();
        second.OnExit();
        Assert.Equal(PatchSafeModeReason.StartupFailed, Run().SafeMode);
        Assert.Equal(PatchSafeModeReason.StartupFailed, Run(isRoot: false).SafeMode);

        // 用户选择重新加载
        second.EndSafeMode();
        var third = Run();
        Assert.Equal(PatchSafeModeReason.None, third.SafeMode);
        Assert.Equal(11, PatchTargets.Safe());
    }

    /// <summary>
    /// 主窗口加载后正常退出即确认启动成功；发生致命异常时不确认。
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void OnExit_ConfirmsOnlyHealthyStartup(bool crashed, bool markerExpected)
    {
        var id = crashed ? "exit_crashed" : "exit_ok";
        CreatePlugin(id, crashed ? nameof(PatchTargets.ExitCrashed) : nameof(PatchTargets.ExitOk), addend: 10);
        Enable(id);

        var session = Run();
        _ = session.ConfirmStartupAsync();
        if (crashed)
        {
            session.OnFatalError();
        }

        session.OnExit();

        Assert.Equal(markerExpected, File.Exists(MarkerPath));
    }

    /// <summary>
    /// 主实例正在启动时，其他实例照常加载，不当成启动失败。
    /// </summary>
    [Fact]
    public void Run_NonRootLoadsWhileRootIsStarting()
    {
        CreatePlugin("concurrent", nameof(PatchTargets.Concurrent), addend: 10);
        Enable("concurrent");
        Run();
        new Harmony("plugin:concurrent").UnpatchAll("plugin:concurrent");

        Assert.Equal(PatchSafeModeReason.None, Run(isRoot: false).SafeMode);
        Assert.Equal(11, PatchTargets.Concurrent());
    }

    /// <summary>
    /// 命令行要求安全模式时不加载，也不改动标记。
    /// </summary>
    [Fact]
    public void Run_HonorsSafeModeArgument()
    {
        CreatePlugin("argument", nameof(PatchTargets.NotEnabled), addend: 1);
        Enable("argument");

        var session = Run(safeMode: true);

        Assert.Equal(PatchSafeModeReason.CommandLine, session.SafeMode);
        Assert.Empty(session.Loads);
        Assert.False(File.Exists(MarkerPath));
    }

    /// <summary>
    /// 没有已启用的补丁插件时清除上次留下的标记。
    /// </summary>
    [Fact]
    public void Run_ClearsMarkerWhenNothingEnabled()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
        File.WriteAllText(MarkerPath, """{ "state": "safe_mode" }""");

        var session = Run();

        Assert.Equal(PatchSafeModeReason.None, session.SafeMode);
        Assert.False(File.Exists(MarkerPath));
    }

    /// <summary>
    /// 配置文件损坏或内容不符时按没有启用处理，不影响启动。
    /// </summary>
    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("""{ "pluginConfig": null }""")]
    [InlineData("""{ "pluginConfig": { "enabledPlugins": "config" } }""")]
    public void Run_IgnoresUnreadableConfig(string json)
    {
        CreatePlugin("config", nameof(PatchTargets.NotEnabled), addend: 1);
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, json);

        Assert.Empty(Run().Loads);
        Assert.Equal(1, PatchTargets.NotEnabled());
    }

    /// <summary>
    /// 日志创建前写入的内容按原顺序补写，之后直接输出。
    /// </summary>
    [Fact]
    public void DeferredLogger_ReplaysInOrder()
    {
        var loggers = new DeferredLoggerFactory();
        var logger = loggers.CreateLogger("A");
        logger.LogInformation("第 {Index} 条", 1);
        loggers.CreateLogger("B").LogWarning("第 {Index} 条", 2);
        Assert.Empty(_logs.Entries);

        loggers.Attach(_logs);
        logger.LogInformation("第 {Index} 条", 3);

        Assert.Equal(["A|Information|第 1 条", "B|Warning|第 2 条", "A|Information|第 3 条"], _logs.Entries);
    }

    /// <summary>
    /// 执行一次启动时的加载。
    /// </summary>
    private PatchSession Run(bool isRoot = true, bool safeMode = false)
    {
        var loggers = new DeferredLoggerFactory();
        loggers.Attach(_logs);
        var guard = new PatchStartupGuard(MarkerPath, loggers.CreateLogger("guard"));
        return new PatchPluginLoader(PluginsDirectory, ConfigPath, guard, loggers).Run(isRoot, safeMode);
    }

    /// <summary>
    /// 写入只含启用列表的配置文件。
    /// </summary>
    private void Enable(params string[] pluginIds)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new { pluginConfig = new { enabledPlugins = pluginIds } }));
    }

    /// <summary>
    /// 生成一个插件：清单，以及含 [HarmonyPatch] 补丁类的程序集。
    /// </summary>
    /// <param name="id">插件标识。</param>
    /// <param name="target">要修改的 <see cref="PatchTargets"/> 方法。</param>
    /// <param name="addend">后置补丁给返回值加上的数；为 null 时补丁不修改返回值。</param>
    /// <param name="extraTarget">另一个补丁类的目标方法，用来测试找不到目标的情况。</param>
    /// <param name="version">插件版本。</param>
    /// <param name="patch">清单是否标明为补丁插件。</param>
    /// <param name="pending">放到 .pending 目录，等待下次启动替换。</param>
    /// <param name="moveNext">修改异步方法的状态机。</param>
    /// <param name="targets">目标方法所在的类型，默认为 <see cref="PatchTargets"/>。</param>
    private void CreatePlugin(string id, string target, int? addend, string? extraTarget = null, string version = "1.0.0",
        bool patch = true, bool pending = false, bool moveNext = false, Type? targets = null)
    {
        _pluginIds.Add(id);
        var directory = pending ? Path.Combine(PluginsDirectory, ".pending", id) : Path.Combine(PluginsDirectory, id);
        Directory.CreateDirectory(directory);
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("PatchPlugin_" + id), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("main");
        targets ??= typeof(PatchTargets);
        DefinePatchClass(module, "MainPatch", targets, target, addend, moveNext);
        if (extraTarget is not null)
        {
            DefinePatchClass(module, "OtherPatch", targets, extraTarget, addend, moveNext: false);
        }

        assembly.Save(Path.Combine(directory, id + ".dll"));
        var manifest = new PluginManifest
        {
            ManifestVersion = 1,
            Id = id,
            Name = id,
            Version = version,
            Entry = id + ".dll",
            SdkVersion = "0.68.1-alpha.1",
            Patch = patch,
        };
        File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(manifest, Global.ManifestJsonOptions));
    }

    /// <summary>
    /// 生成并加载没有调试标记的目标程序集（与发布版的主程序相同），等价于：
    /// <code>public static class Targets { public static int Caller() => Callee(); public static int Callee() => 1; }</code>
    /// </summary>
    private Type CreateOptimizedTargets()
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("PatchOptimizedTargets"), typeof(object).Assembly);
        var type = assembly.DefineDynamicModule("main").DefineType("Targets", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var callee = type.DefineMethod("Callee", MethodAttributes.Public | MethodAttributes.Static, typeof(int), Type.EmptyTypes);
        var il = callee.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        il = type.DefineMethod("Caller", MethodAttributes.Public | MethodAttributes.Static, typeof(int), Type.EmptyTypes).GetILGenerator();
        il.Emit(OpCodes.Call, callee);
        il.Emit(OpCodes.Ret);
        type.CreateType();
        var path = Path.Combine(_root, "PatchOptimizedTargets.dll");
        assembly.Save(path);
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path).GetType("Targets", throwOnError: true)!;
    }

    /// <summary>
    /// 定义补丁类，等价于：
    /// <code>[HarmonyPatch(typeof(targets), "目标")] static class X { static void Postfix(ref int __result) => __result += addend; }</code>
    /// </summary>
    private static void DefinePatchClass(ModuleBuilder module, string name, Type targets, string target, int? addend, bool moveNext)
    {
        var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        type.SetCustomAttribute(moveNext
            ? new CustomAttributeBuilder(typeof(HarmonyPatch).GetConstructor([typeof(Type), typeof(string), typeof(MethodType)])!,
                [targets, target, MethodType.Async])
            : new CustomAttributeBuilder(typeof(HarmonyPatch).GetConstructor([typeof(Type), typeof(string)])!,
                [targets, target]));
        var postfix = type.DefineMethod("Postfix", MethodAttributes.Public | MethodAttributes.Static, typeof(void),
            addend is null ? Type.EmptyTypes : [typeof(int).MakeByRefType()]);
        var il = postfix.GetILGenerator();
        if (addend is { } value)
        {
            postfix.DefineParameter(1, ParameterAttributes.None, "__result");
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldind_I4);
            il.Emit(OpCodes.Ldc_I4, value);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stind_I4);
        }

        il.Emit(OpCodes.Ret);
        type.CreateType();
    }

    /// <summary>
    /// 记录日志内容，格式为“类别|级别|内容”。
    /// </summary>
    private sealed class RecordingLoggerFactory : ILoggerFactory
    {
        /// <summary>
        /// 已写入的日志。
        /// </summary>
        public List<string> Entries { get; } = [];

        /// <inheritdoc />
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);

        /// <inheritdoc />
        public void AddProvider(ILoggerProvider provider)
        {
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }

        /// <summary>
        /// 写入 <see cref="Entries"/> 的日志。
        /// </summary>
        private sealed class Logger(string category, List<string> entries) : ILogger
        {
            /// <inheritdoc />
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            /// <inheritdoc />
            public bool IsEnabled(LogLevel logLevel) => true;

            /// <inheritdoc />
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => entries.Add($"{category}|{logLevel}|{formatter(state, exception)}");
        }
    }
}

/// <summary>
/// 供测试插件修改的方法，每个测试使用不同的方法，互不影响。必须是公开类型，生成的插件程序集才能引用。
/// </summary>
public static class PatchTargets
{
    /// <summary>两个插件同时修改。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Shared() => 1;

    /// <summary>不应被修改。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NotEnabled() => 1;

    /// <summary>补丁应用后被撤销。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RollbackBad() => 1;

    /// <summary>其他插件失败时仍然生效。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RollbackGood() => 1;

    /// <summary>升级后的插件修改。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Upgraded() => 1;

    /// <summary>非主实例加载。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Child() => 1;

    /// <summary>安全模式。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Safe() => 1;

    /// <summary>主实例启动期间其他实例加载。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Concurrent() => 1;

    /// <summary>正常退出。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ExitOk() => 1;

    /// <summary>致命异常后退出。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ExitCrashed() => 1;

    /// <summary>异步方法。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> RunAsync()
    {
        await Task.Yield();
        return 1;
    }
}
