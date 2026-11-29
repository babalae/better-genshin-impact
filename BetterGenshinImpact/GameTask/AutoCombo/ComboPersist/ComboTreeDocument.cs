using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 一棵已持久化的连招行为树：树本身 + 建树元数据
/// <para>
/// 对应磁盘上的一个 <c>User/AutoCombo/Trees/&lt;id&gt;.json</c>。
/// 这份文档可以在没有游戏、没有网络、没有模型的任何环境下读写与编辑。
/// </para>
/// </summary>
public sealed class ComboTreeDocument
{
    /// <summary>当前 schema 版本。节点词汇表或字段语义发生不兼容变化时递增</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>版本号，用于拒绝加载更高版本创建的文件</summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>
    /// 稳定标识，同时是文件名主体。另存为时生成新 id。
    /// 手写文件可省略：加载时以文件名回填，避免为了改个名字还得同步两处。
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>显示名，可重复、可随时改，不影响文件名。手写文件省略时回填为 id</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>
    /// 建树时的队伍成员名，顺序即队伍顺序。
    /// 加载时用于校验当前队伍是否匹配 —— <see cref="AutoFight.Model.Avatar"/> 是运行时实例，无法持久化，只能存名字。
    /// </summary>
    [JsonPropertyName("avatarNames")]
    public required List<string> AvatarNames { get; init; }

    /// <summary>建树完成时间。元数据，允许改写（另存为时刷新建树时间）</summary>
    [JsonPropertyName("builtAt")]
    public DateTimeOffset BuiltAt { get; set; } = DateTimeOffset.Now;

    /// <summary>建树使用的模型名，仅作记录</summary>
    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    /// <summary>用户备注</summary>
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    /// <summary>
    /// 手动技能CD覆盖。<c>SetManualSkillCd</c> 改的是 <c>Avatar.ManualSkillCd</c> 而非树节点，
    /// 必须单独持久化，否则回放出来的树冷却判断会与实际不一致。
    /// </summary>
    [JsonPropertyName("manualSkillCds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, double>? ManualSkillCds { get; init; }

    /// <summary>主连招树根节点</summary>
    [JsonPropertyName("main")]
    public required ComboTreeNodeDto Main { get; init; }

    /// <summary>兜底攻击树根节点。建树时兜底失败会降级为单普攻，因此通常也存在</summary>
    [JsonPropertyName("fallback")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ComboTreeNodeDto? Fallback { get; init; }

    /// <summary>队伍签名：角色名排序后拼接，用于「按配队分类」分组</summary>
    [JsonIgnore]
    public string TeamSignature => BuildTeamSignature(AvatarNames);

    /// <summary>主树节点总数</summary>
    [JsonIgnore]
    public int MainNodeCount => Main.CountNodes();

    /// <summary>生成本文档的轻量摘要（列表页用，不持有整棵树）</summary>
    public ComboTreeSummary ToSummary() => new()
    {
        Id = Id,
        Name = Name,
        AvatarNames = AvatarNames,
        BuiltAt = BuiltAt,
        Note = Note,
        MainNodeCount = MainNodeCount,
        HasFallback = Fallback is not null,
        SchemaVersion = SchemaVersion,
    };

    /// <summary>
    /// 构造队伍签名：角色名排序后以「|」拼接。
    /// 排序保证「雷电将军+行秋」与「行秋+雷电将军」归为同一组。
    /// </summary>
    public static string BuildTeamSignature(IEnumerable<string> avatarNames)
        => string.Join("|", avatarNames.OrderBy(n => n, StringComparer.Ordinal));
}

/// <summary>
/// 连招树列表项：只含列表与分组需要的字段，避免为渲染列表反序列化整棵树
/// </summary>
public sealed class ComboTreeSummary
{
    /// <summary>稳定标识</summary>
    public required string Id { get; init; }

    /// <summary>显示名</summary>
    public required string Name { get; init; }

    /// <summary>队伍成员名（顺序即队伍顺序）</summary>
    public required IReadOnlyList<string> AvatarNames { get; init; }

    /// <summary>建树完成时间</summary>
    public DateTimeOffset BuiltAt { get; init; }

    /// <summary>用户备注</summary>
    public string? Note { get; init; }

    /// <summary>主树节点总数</summary>
    public int MainNodeCount { get; init; }

    /// <summary>是否带兜底树</summary>
    public bool HasFallback { get; init; }

    /// <summary>文件 schema 版本</summary>
    public int SchemaVersion { get; init; }

    /// <summary>队伍签名，用于分组</summary>
    public string TeamSignature => ComboTreeDocument.BuildTeamSignature(AvatarNames);

    /// <summary>队伍显示名：按原顺序以「·」连接</summary>
    public string TeamDisplayName => string.Join("·", AvatarNames);
}
