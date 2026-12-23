using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 计划全部任务结束后对游戏、软件和电脑的操作。
/// </summary>
public enum PuloniaCompletionAction
{
    /// <summary>不做任何操作，默认值。</summary>
    None = 0,

    /// <summary>关闭游戏。</summary>
    CloseGame = 1,

    /// <summary>关闭执行本次运行的 BetterGI。</summary>
    CloseApp = 2,

    /// <summary>关闭游戏和 BetterGI。</summary>
    CloseGameAndApp = 3,

    /// <summary>关闭游戏并关机。</summary>
    Shutdown = 4
}

/// <summary>
/// 计划的“完成后”设置，普通计划和一条龙都支持；不可变，修改时整体替换。
/// 只对直接运行的计划生效：被其他计划引用时不执行，只运行计划中的某个任务时也不执行。
/// </summary>
public sealed record PuloniaPlanCompletion
{
    /// <summary>全部任务结束后的操作；手动停止或账户准备失败时不执行。</summary>
    [JsonProperty("action")]
    [JsonConverter(typeof(StringEnumConverter), typeof(SnakeCaseNamingStrategy))]
    public PuloniaCompletionAction Action { get; init; }

    /// <summary>是否在任务跑完后检查每日委托奖励是否领取，并发送通知。</summary>
    [JsonProperty("check_rewards")]
    public bool CheckRewards { get; init; }

    /// <summary>是否在开始和结束时发送通知。</summary>
    [JsonProperty("notify")]
    public bool Notify { get; init; }
}
