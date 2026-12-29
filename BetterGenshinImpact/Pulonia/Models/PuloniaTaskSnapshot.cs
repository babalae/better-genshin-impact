using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 提交运行时固定的不可变、可序列化快照。
/// </summary>
public sealed class PuloniaTaskSnapshot
{
    /// <summary>
    /// 入口计划 ID。
    /// </summary>
    [JsonProperty("plan_id")]
    public string PlanId { get; }

    /// <summary>
    /// 入口计划内容修订号。
    /// </summary>
    [JsonProperty("revision")]
    public long Revision { get; }

    /// <summary>
    /// 准备完成时间，使用 UTC。
    /// </summary>
    [JsonProperty("prepared_at")]
    public DateTimeOffset PreparedAt { get; }

    /// <summary>
    /// 为哪个账号运行，准备时固定；只有一个账号时为空，运行开始时由游戏里的 UID 确定，写入运行记录。
    /// 不代表已经核验游戏 UID。
    /// </summary>
    [JsonProperty("account_id")]
    public string? AccountId { get; }

    /// <summary>准备时固定的账号资料 JSON；<see cref="AccountId"/> 为空时为空。</summary>
    [JsonProperty("genshin_account_json")]
    public string? GenshinAccountJson { get; }

    /// <summary>
    /// 固定后的只读执行树。
    /// </summary>
    [JsonProperty("root_task")]
    public PuloniaTaskPreparedTask RootTask { get; }

    /// <summary>
    /// 入口及引用计划的原始 JSON，包含修订和账号绑定。
    /// </summary>
    [JsonProperty("plan_json_by_id")]
    public IReadOnlyDictionary<string, string> PlanJsonById { get; }

    /// <summary>开始前需要用户知道的事，例如账号没有所选的战斗队伍；没有时为空列表。</summary>
    [JsonProperty("notices")]
    public IReadOnlyList<string> Notices { get; }

    /// <summary>没有需要说明的事时不写入文件，由 Newtonsoft.Json 按名称调用。</summary>
    public bool ShouldSerializeNotices() => Notices.Count > 0;

    /// <summary>
    /// 复制来源记录并建立只读快照。
    /// </summary>
    /// <param name="plan">入口计划副本</param>
    /// <param name="account">为哪个账号运行；只有一个账号时为空</param>
    /// <param name="root">准备好的根节点</param>
    /// <param name="plans">入口及引用计划的原始 JSON</param>
    /// <param name="notices">开始前需要用户知道的事</param>
    internal PuloniaTaskSnapshot(PuloniaTaskPlan plan, PuloniaGenshinAccountProfile? account, PuloniaTaskPreparedTask root,
        Dictionary<string, string> plans, IEnumerable<string> notices)
    {
        PlanId = plan.Id;
        Revision = plan.Revision;
        PreparedAt = DateTimeOffset.UtcNow;
        AccountId = account?.Id;
        // 用独立的不可变 JSON 固定账号资料，不暴露可被编辑的模型对象。
        GenshinAccountJson = account is null ? null : PuloniaTaskJson.Write(account);
        RootTask = root;
        Notices = [.. notices];
        PlanJsonById = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(plans));
    }

    /// <summary>
    /// 从持久化运行快照恢复不可变对象。
    /// </summary>
    [JsonConstructor]
    internal PuloniaTaskSnapshot(string planId, long revision, DateTimeOffset preparedAt, string? accountId,
        PuloniaTaskPreparedTask rootTask, IDictionary<string, string> planJsonById,
        string? genshinAccountJson = null, IReadOnlyList<string>? notices = null)
    {
        PlanId = planId;
        Revision = revision;
        PreparedAt = preparedAt;
        AccountId = accountId;
        GenshinAccountJson = genshinAccountJson;
        RootTask = rootTask;
        Notices = notices ?? [];
        PlanJsonById = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(planJsonById));
    }

    /// <summary>
    /// 输出运行快照供持久化和执行记录查看。
    /// </summary>
    public string ToJson() => PuloniaTaskJson.Write(this);
}
