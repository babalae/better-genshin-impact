using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 命令行参数统一解析，启动时解析一次，各处查询解析结果。
/// </summary>
public class CommandLineOptions
{
    public const string InstanceArgument = "--instance";
    public const string InstanceNameArgument = "--instance-name";
    public const string RestartFromProcessIdArgument = "--restart-from-pid";

    private static CommandLineOptions? _instance;

    public static CommandLineOptions Instance => _instance ??= Parse(Environment.GetCommandLineArgs());

    /// <summary>跨进程启动时按调用方工作目录解析结果路径，提权或单实例转发不会改变文件位置。</summary>
    internal static string[] GetActivationArguments()
    {
        var args = Environment.GetCommandLineArgs();
        if (Instance.ResultPath is { } path)
        {
            var index = Array.FindIndex(args, arg => arg.Trim().Equals("--result", StringComparison.OrdinalIgnoreCase));
            args[index + 1] = Path.GetFullPath(path);
        }
        return args;
    }

    public CommandLineAction Action { get; }
    /// <summary>命令行指定运行的已保存计划 ID，不接受路径或任意 JSON。</summary>
    public string? PuloniaPlanId { get; private set; }
    /// <summary>计划列表写入文件，未指定时写标准输出。</summary>
    public string? OutputPath { get; private set; }
    /// <summary>运行归档后退出本次启动的进程；计划的通知和奖励检查照常进行，“完成后”的关闭操作（含关机）不执行，由调用方负责。</summary>
    public bool ExitOnComplete { get; private set; }
    /// <summary>本次运行的 JSON 结果文件。</summary>
    public string? ResultPath { get; private set; }
    /// <summary>调用方创建的 Windows 取消事件名。</summary>
    public string? CancelEventName { get; private set; }
    /// <summary>无法独占启动时拒绝转发。</summary>
    public bool NoForward { get; private set; }
    /// <summary>由发起进程负责退出码、结果文件和取消事件，不能把这些操作转交给已有实例。</summary>
    public bool RequiresExclusiveInstance => NoForward || ExitOnComplete
        || !string.IsNullOrWhiteSpace(ResultPath) || !string.IsNullOrWhiteSpace(CancelEventName);
    /// <summary>仅抑制 BetterGI 内置的系统电源操作（SystemControl.Shutdown()），不限制用户编写的 shell 任务节点；计划“完成后”的关机改为只关闭游戏。</summary>
    public bool NoPowerAction { get; private set; }
    /// <summary>仅带运行控制参数的请求走托管流程，普通命令仍只入队。</summary>
    public bool IsManagedPuloniaRun => Action == CommandLineAction.PuloniaRun
        && (RequiresExclusiveInstance || NoPowerAction);
    /// <summary>是否应交给 Pulonia 内核，避免旧启动流程触碰游戏。</summary>
    public bool IsPuloniaAction => Action is CommandLineAction.PuloniaRun or CommandLineAction.PuloniaPlans;

    /// <summary>
    /// 当前 BetterGI 的实例类型。
    /// </summary>
    public BetterGiInstanceType InstanceType { get; }

    /// <summary>
    /// 是否通过命令行明确指定了只能作为客户端运行的实例类型。
    /// </summary>
    public bool HasExplicitInstanceType { get; }

    /// <summary>
    /// 实例名（--instance-name），只对网页版实例有意义，未校验。
    /// </summary>
    public string? InstanceName { get; }

    /// <summary>
    /// 应用重启时被替换的旧进程 ID。
    /// </summary>
    public int? RestartFromProcessId { get; }

    /// <summary>
    /// startOneDragon 时可选的配置名称（第 3 个参数）
    /// </summary>
    public string? OneDragonConfigName { get; }

    /// <summary>
    /// --startGroups 时传入的组名列表（第 3 个参数起）
    /// </summary>
    public string[] GroupNames { get; } = [];

    /// <summary>
    /// 是否有命令行任务参数（startOneDragon / --startGroups / start）
    /// </summary>
    public bool HasTaskArgs => Action != CommandLineAction.None;

    /// <summary>
    /// 是否是需要任务自行处理游戏启动的命令
    /// （一条龙、配置组由各自流程中的 TaskRunner 按需启动游戏）
    /// </summary>
    public bool ShouldDeferGameStart => Action is CommandLineAction.StartOneDragon
        or CommandLineAction.StartGroups || IsPuloniaAction;

    private CommandLineOptions(
        CommandLineAction action,
        string? oneDragonConfigName = null,
        string[]? groupNames = null,
        BetterGiInstanceType instanceType = BetterGiInstanceType.Primary,
        bool hasExplicitInstanceType = false,
        int? restartFromProcessId = null,
        string? instanceName = null)
    {
        Action = action;
        OneDragonConfigName = oneDragonConfigName;
        GroupNames = groupNames ?? [];
        InstanceType = instanceType;
        HasExplicitInstanceType = hasExplicitInstanceType;
        RestartFromProcessId = restartFromProcessId;
        InstanceName = instanceName;
    }

    internal static CommandLineOptions Parse(string[] args)
    {
        var launchArgs = args.Skip(1).Select(x => x.Trim()).ToArray();
        // 在读取全局参数前识别 Pulonia 命令，避免缺值的实例选项吞掉命令或控制开关。
        var listing = launchArgs.Contains("--pulonia-plans", StringComparer.OrdinalIgnoreCase);
        var isPulonia = listing || launchArgs.Contains("--pulonia-run", StringComparer.OrdinalIgnoreCase);
        var seenGlobalOptions = isPulonia ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        var instanceType = BetterGiInstanceType.Primary;
        var hasExplicitInstanceType = false;
        int? restartFromProcessId = null;
        string? instanceName = null;
        var commandArgs = new List<string>();

        for (var index = 0; index < launchArgs.Length; index++)
        {
            var argument = launchArgs[index];
            if (argument.Equals(InstanceArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (ReadGlobalValue(ref index) is { } instanceTypeValue)
                {
                    var parsedType = instanceTypeValue.ToLowerInvariant() switch
                    {
                        "childsession" => BetterGiInstanceType.ChildSession,
                        "webview" => BetterGiInstanceType.WebView,
                        "primary" => null,
                        _ when isPulonia => throw new ArgumentException($"无法识别的实例类型 {instanceTypeValue}。"),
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

            if (argument.Equals(InstanceNameArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (ReadGlobalValue(ref index) is { } instanceNameValue)
                {
                    instanceName = instanceNameValue;
                }
                continue;
            }

            if (argument.Equals(RestartFromProcessIdArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(ReadGlobalValue(ref index), out var parsedProcessId) && parsedProcessId > 0)
                {
                    restartFromProcessId = parsedProcessId;
                }
                else if (isPulonia)
                {
                    throw new ArgumentException($"{RestartFromProcessIdArgument} 需要正整数进程 ID。");
                }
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
        // 运行控制开关可以放在命令前后，带值的参数始终与它的值相邻。
        if (isPulonia
            || arg1.ToLowerInvariant() is "--json" or "--out" or "--exit-on-complete" or "--result"
                or "--cancel-event" or "--no-forward" or "--no-power-action")
        {
            var options = Create(listing ? CommandLineAction.PuloniaPlans : CommandLineAction.PuloniaRun);
            options.ParsePulonia(commandArgs);
            return options;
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

        // 旧启动命令继续容忍缺值和重复参数，仅对 Pulonia 严格校验。
        string? ReadGlobalValue(ref int index)
        {
            var option = launchArgs[index];
            var value = ++index < launchArgs.Length ? launchArgs[index] : null;
            if (seenGlobalOptions is null) return value;
            if (!seenGlobalOptions.Add(option))
                throw new ArgumentException($"重复参数 {option}。");
            if (string.IsNullOrEmpty(value) || value.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"{option} 缺少参数值。");
            return value;
        }

        CommandLineOptions Create(
            CommandLineAction action,
            string? oneDragonConfigName = null,
            string[]? groupNames = null)
        {
            return new CommandLineOptions(
                action,
                oneDragonConfigName,
                groupNames,
                instanceType,
                hasExplicitInstanceType,
                restartFromProcessId,
                instanceName);
        }
    }

    /// <summary>严格区分列举与运行参数，避免无效的控制开关被静默忽略。</summary>
    private void ParsePulonia(List<string> args)
    {
        var listing = Action == CommandLineAction.PuloniaPlans;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Count; i++)
        {
            var option = args[i].ToLowerInvariant();
            if (!seen.Add(option))
                throw new ArgumentException($"重复参数 {option}。");

            // 值缺失时不能把后一个开关当成路径或事件名。
            string ReadValue()
            {
                if (++i >= args.Count || args[i].Length == 0 || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"{option} 缺少参数值。");
                return args[i];
            }

            switch (option)
            {
                case "--pulonia-plans" or "--json" when listing: break;
                case "--out" when listing: OutputPath = ReadValue(); break;
                case "--pulonia-run" when !listing: PuloniaPlanId = ReadValue(); break;
                case "--exit-on-complete" when !listing: ExitOnComplete = true; break;
                case "--result" when !listing: ResultPath = ReadValue(); break;
                case "--cancel-event" when !listing: CancelEventName = ReadValue(); break;
                case "--no-forward" when !listing: NoForward = true; break;
                case "--no-power-action" when !listing: NoPowerAction = true; break;
                default: throw new ArgumentException($"无效的 Pulonia 参数 {args[i]}。");
            }
        }

        if (listing && !seen.Contains("--json"))
            throw new ArgumentException("--pulonia-plans 需要 --json。");
        if (!listing)
        {
            if (PuloniaPlanId is null)
                throw new ArgumentException("--pulonia-run 需要且只接受一个计划 ID。");
            PuloniaTaskValidator.ValidateId(PuloniaPlanId, "--pulonia-run");
        }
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

    /// <summary>只读列举已保存的计划。</summary>
    PuloniaPlans,
}
