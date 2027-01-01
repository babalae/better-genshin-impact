using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 计划为全部账号做完后，对游戏、电脑和软件的操作，可以同时选择多项。
/// </summary>
[Flags]
public enum PuloniaCompletionAction
{
    /// <summary>不做任何操作，默认值。</summary>
    None = 0,

    /// <summary>关闭这些账号的游戏，包括用户自己打开的；在桌面分身里玩的，一并注销分身。</summary>
    CloseGame = 1,

    /// <summary>关闭 BetterGI。</summary>
    CloseApp = 2,

    /// <summary>关闭游戏和 BetterGI。单选时期保存过的组合名称，保留以便读取已有计划。</summary>
    CloseGameAndApp = CloseGame | CloseApp,

    /// <summary>关机。</summary>
    Shutdown = 4,

    /// <summary>关闭桌面分身。<see cref="CloseGame"/> 已经包含它，只保留名称以便读取已有计划，读取后换成 <see cref="CloseGame"/>。</summary>
    CloseChildSession = 8
}

/// <summary>
/// 计划的“完成后”设置，普通计划和一条龙都支持；不可变，修改时整体替换。
/// 只对直接运行的计划生效：被其他计划引用时不执行，只运行计划中的某个任务时也不执行。
/// </summary>
public sealed record PuloniaPlanCompletion
{
    /// <summary><see cref="Action"/> 的值，不包含旧名称。</summary>
    private readonly PuloniaCompletionAction _action;

    /// <summary>全部任务结束后的操作，多项以逗号分隔保存；手动停止或账号准备失败时不执行。</summary>
    [JsonProperty("action")]
    [JsonConverter(typeof(StringEnumConverter), typeof(SnakeCaseNamingStrategy))]
    public PuloniaCompletionAction Action
    {
        get => _action;
        init => _action = value.HasFlag(PuloniaCompletionAction.CloseChildSession)
            ? value & ~PuloniaCompletionAction.CloseChildSession | PuloniaCompletionAction.CloseGame
            : value;
    }

    /// <summary>是否在任务跑完后检查每日委托奖励是否领取，并发送通知。</summary>
    [JsonProperty("check_rewards")]
    public bool CheckRewards { get; init; }

    /// <summary>是否在开始和结束时发送通知。</summary>
    [JsonProperty("notify")]
    public bool Notify { get; init; }
}
