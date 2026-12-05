using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 连招行为树节点 DTO
/// <para>
/// 参数全部用可空类型：<c>null</c> 表示"该节点没有这个参数"，而 <c>false</c> / <c>0</c> 是有效取值。
/// 回放与 GUI 编辑都依赖这个区分，不能用默认值兜底。
/// </para>
/// <para>
/// 只描述"怎么建树"，不描述"运行时状态"。队伍成员、黑板、节点实例状态都不在这里。
/// </para>
/// </summary>
public sealed class ComboTreeNodeDto
{
    /// <summary>节点类型，取值见 <see cref="ComboTreeNodeTypes"/>，与建树工具名的 snake_case 形式一致</summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>节点显示名，仅用于阅读与 ASCII 预览，不参与行为</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>目标角色名（角色相关节点必填）</summary>
    [JsonPropertyName("avatar")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Avatar { get; init; }

    /// <summary>是否长按（仅战技类节点有该参数；爆发类节点没有）</summary>
    [JsonPropertyName("hold")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Hold { get; init; }

    /// <summary>持续秒数（按时长循环节点、行走、冲刺）</summary>
    [JsonPropertyName("seconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Seconds { get; init; }

    /// <summary>循环轮数（按轮数循环节点）</summary>
    [JsonPropertyName("times")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Times { get; init; }

    /// <summary>行走方向，w/a/s/d 之一</summary>
    [JsonPropertyName("direction")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Direction { get; init; }

    /// <summary>
    /// 子节点。复合节点在构建时为非 null（可能为空列表），叶子节点为 null。
    /// 该列表在提取阶段可追加，序列化后即为嵌套结构。
    /// </summary>
    [JsonPropertyName("children")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ComboTreeNodeDto>? Children { get; init; }

    /// <summary>是否为复合节点（以词汇表为准，不看 Children 是否为空）</summary>
    [JsonIgnore]
    public bool IsComposite => ComboTreeNodeTypes.IsComposite(Type);

    /// <summary>本节点及其全部后代的节点数</summary>
    public int CountNodes() => 1 + (Children?.Sum(c => c.CountNodes()) ?? 0);

    /// <summary>本节点及其全部后代（先序）</summary>
    public IEnumerable<ComboTreeNodeDto> EnumerateSelfAndDescendants()
    {
        yield return this;
        if (Children is null)
        {
            yield break;
        }

        foreach (var child in Children)
        {
            foreach (var node in child.EnumerateSelfAndDescendants())
            {
                yield return node;
            }
        }
    }

    /// <summary>树的显示摘要，用于日志与测试失败信息</summary>
    public override string ToString() => $"{Type}({Name})";
}
