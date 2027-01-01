using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 命令行参数统一解析，启动时解析一次，各处查询解析结果。
/// </summary>
public class CommandLineOptions
{
    public const string InstanceArgument = "--instance";
    /// <summary>后台进程所属账号的参数，只由主程序启动后台进程时使用。</summary>
    public const string InstanceAccountArgument = "--instance-account";
    public const string RestartFromProcessIdArgument = "--restart-from-pid";
    /// <summary>为哪个账号执行命令的参数，后面是名称、UID 或账号 ID，可以写多次。</summary>
    public const string AccountArgument = "--account";
    /// <summary>安全模式参数：本次启动不加载补丁插件。</summary>
    public const string SafeModeArgument = "--safe-mode";

    private static CommandLineOptions? _instance;

    public static CommandLineOptions Instance => _instance ??= Parse(Environment.GetCommandLineArgs());

    public CommandLineAction Action { get; }
    /// <summary>命令行指定运行的已保存计划 ID，不接受路径或任意 JSON。</summary>
    public string? PuloniaPlanId { get; }
    /// <summary>是否应交给 Pulonia 内核，避免旧启动流程触碰游戏。</summary>
    public bool IsPuloniaAction => Action is CommandLineAction.PuloniaRun;

    /// <summary>
    /// 当前 BetterGI 的实例类型。
    /// </summary>
    public BetterGiInstanceType InstanceType { get; }

    /// <summary>
    /// 是否通过命令行明确指定了只能作为客户端运行的实例类型。
    /// </summary>
    public bool HasExplicitInstanceType { get; }

    /// <summary>
    /// 后台进程所属的账号 ID（--instance-account）；主程序为 null。
    /// </summary>
    public string? InstanceAccountId { get; }

    /// <summary>
    /// 应用重启时被替换的旧进程 ID。
    /// </summary>
    public int? RestartFromProcessId { get; }

    /// <summary>
    /// 是否要求安全模式（--safe-mode）：本次启动不加载补丁插件。
    /// </summary>
    public bool SafeMode { get; }

    /// <summary>
    /// startOneDragon 时可选的配置名称（第 3 个参数）
    /// </summary>
    public string? OneDragonConfigName { get; }

    /// <summary>
    /// --startGroups 时传入的组名列表（第 3 个参数起）
    /// </summary>
    public string[] GroupNames { get; } = [];

    /// <summary>
    /// 为哪些账号执行命令（--account），按填写的顺序；没有填写时为空，由账号列表中的第一个执行。
    /// </summary>
    public IReadOnlyList<string> Accounts { get; }

    /// <summary>
    /// 是否有命令行任务参数（startOneDragon / --startGroups / start）
    /// </summary>
    public bool HasTaskArgs => Action != CommandLineAction.None;

    /// <summary>
    /// 是否是需要任务自行处理游戏启动的命令
    /// （一条龙、配置组由各自流程中的 TaskRunner 按需启动游戏）
    /// </summary>
    public bool ShouldDeferGameStart => Action is CommandLineAction.StartOneDragon
        or CommandLineAction.StartGroups or CommandLineAction.PuloniaRun;

    private CommandLineOptions(
        CommandLineAction action,
        string? oneDragonConfigName = null,
        string[]? groupNames = null,
        BetterGiInstanceType instanceType = BetterGiInstanceType.Primary,
        bool hasExplicitInstanceType = false,
        int? restartFromProcessId = null,
        string? instanceAccountId = null, string? puloniaPlanId = null,
        bool safeMode = false, IReadOnlyList<string>? accounts = null)
    {
        Action = action;
        OneDragonConfigName = oneDragonConfigName;
        GroupNames = groupNames ?? [];
        InstanceType = instanceType;
        HasExplicitInstanceType = hasExplicitInstanceType;
        RestartFromProcessId = restartFromProcessId;
        InstanceAccountId = instanceAccountId;
        PuloniaPlanId = puloniaPlanId;
        SafeMode = safeMode;
        Accounts = accounts ?? [];
    }

    internal static CommandLineOptions Parse(string[] args)
    {
        var launchArgs = args.Skip(1).Select(x => x.Trim()).ToArray();
        var instanceType = BetterGiInstanceType.Primary;
        var hasExplicitInstanceType = false;
        int? restartFromProcessId = null;
        string? instanceAccountId = null;
        var safeMode = false;
        var accounts = new List<string>();
        var commandArgs = new List<string>();

        for (var index = 0; index < launchArgs.Length; index++)
        {
            var argument = launchArgs[index];
            if (argument.Equals(InstanceArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadNext(launchArgs, ref index, out var instanceTypeValue))
                {
                    var parsedType = instanceTypeValue.ToLowerInvariant() switch
                    {
                        "childsession" => BetterGiInstanceType.ChildSession,
                        "webview" => BetterGiInstanceType.WebView,
                        _ => (BetterGiInstanceType?)null
                    };
                    if (parsedType is not null)
                    {
                        instanceType = parsedType.Value;
                        hasExplicitInstanceType = true;
                    }
                }
                continue;
            }

            if (argument.Equals(InstanceAccountArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadNext(launchArgs, ref index, out var accountIdValue))
                {
                    instanceAccountId = accountIdValue;
                }
                continue;
            }

            if (argument.Equals(RestartFromProcessIdArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadNext(launchArgs, ref index, out var processIdValue)
                    && int.TryParse(processIdValue, out var parsedProcessId)
                    && parsedProcessId > 0)
                {
                    restartFromProcessId = parsedProcessId;
                }
                continue;
            }

            if (argument.Equals(AccountArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadNext(launchArgs, ref index, out var account))
                {
                    accounts.Add(account);
                }
                continue;
            }

            if (argument.Equals(SafeModeArgument, StringComparison.OrdinalIgnoreCase))
            {
                safeMode = true;
                continue;
            }

            commandArgs.Add(argument);
        }

        if (commandArgs.Count == 0)
        {
            return Create(CommandLineAction.None);
        }

        var arg1 = commandArgs[0];
        var extra = commandArgs.Skip(1).ToArray();
        if (arg1.Equals("--pulonia-run", StringComparison.OrdinalIgnoreCase))
        {
            if (extra.Length != 1)
                throw new ArgumentException("--pulonia-run 需要且只接受一个计划 ID。");
            Pulonia.Services.PuloniaTaskValidator.ValidateId(extra[0], "--pulonia-run");
            return Create(CommandLineAction.PuloniaRun, puloniaPlanId: extra[0]);
        }

        if (arg1.Contains("startOneDragon", StringComparison.OrdinalIgnoreCase))
        {
            return Create(
                CommandLineAction.StartOneDragon,
                oneDragonConfigName: extra.Length > 0 ? extra[0] : null);
        }

        if (arg1.Equals("--startGroups", StringComparison.OrdinalIgnoreCase))
        {
            return Create(
                CommandLineAction.StartGroups,
                groupNames: extra);
        }

        if (arg1.Contains("start", StringComparison.OrdinalIgnoreCase))
        {
            return Create(CommandLineAction.Start);
        }

        return Create(CommandLineAction.None);

        CommandLineOptions Create(
            CommandLineAction action,
            string? oneDragonConfigName = null,
            string[]? groupNames = null, string? puloniaPlanId = null)
        {
            return new CommandLineOptions(
                action,
                oneDragonConfigName,
                groupNames,
                instanceType,
                hasExplicitInstanceType,
                restartFromProcessId,
                instanceAccountId, puloniaPlanId,
                safeMode, accounts);
        }
    }

    private static bool TryReadNext(string[] args, ref int index, out string value)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return true;
    }
}

public enum CommandLineAction
{
    /// <summary>双击启动，无命令行参数</summary>
    None,

    /// <summary>纯 "start" — 仅启动截图器</summary>
    Start,

    /// <summary>startOneDragon — 启动一条龙</summary>
    StartOneDragon,

    /// <summary>--startGroups — 启动调度组</summary>
    StartGroups,
    /// <summary>通过计划 ID 手动提交新运行。</summary>
    PuloniaRun,

}
