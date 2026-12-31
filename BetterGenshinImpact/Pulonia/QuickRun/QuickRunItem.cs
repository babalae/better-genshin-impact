using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>
/// 一个可以快速运行的条目：要什么、从哪里来、用什么任务执行。由 <see cref="QuickRunIndex"/> 建立，
/// 不含用户的选择（方案、队伍、设置），那些保存在 <see cref="QuickRunEntry"/>。
/// </summary>
public sealed class QuickRunItem
{
    /// <summary>种类。</summary>
    public required QuickRunItemKind Kind { get; init; }

    /// <summary>唯一键，由种类和名称组成，例如 <c>specialty:幽光星星</c>；不含作者方案，换方案不会产生第二条记录。</summary>
    public required string Key { get; init; }

    /// <summary>界面标题，通常是材料名称。</summary>
    public required string Name { get; init; }

    /// <summary>
    /// 卡片上的简短标题，默认与 <see cref="Name"/> 相同；首领为它掉落的材料，怪物掉落只写最高一档，天赋书只写系列。
    /// </summary>
    public string Title { get => field ?? Name; init; }

    /// <summary>来源说明，例如秘境、首领或怪物名称；没有时为空字符串。</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>图标地址；没有收录时为 null，界面显示名称首字。</summary>
    public string? Icon { get; init; }

    /// <summary>图标对应材料的稀有度，1 到 5，决定图标的底色；没有收录时为 0。</summary>
    public int Rarity { get; init; }

    /// <summary>按分类浏览时所在的分组：地区、怪物强弱，或者矿物与食材；没有时为空字符串，排在最后。</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>内容上线的先后，数值大的后上线，列表中排在前面；没有收录时为 0。</summary>
    public int Order { get; init; }

    /// <summary>除标题和来源外还能搜到它的名称，例如同系列的其他材料、掉落的晶石。</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>任务目标：秘境名称、首领名称、地脉花类型或独立任务类型；路线和脚本为空。</summary>
    public string? Target { get; init; }

    /// <summary>轮换掉落中的一组；只有天赋书和武器秘境材料有。</summary>
    public DomainDropGroup? DropGroup { get; init; }

    /// <summary>可以选择的路线方案；不是路线或仓库里没有路线时为空。</summary>
    public IReadOnlyList<QuickRunRouteOption> Routes { get; init; } = [];

    /// <summary>脚本资源；只有脚本条目有。</summary>
    public PuloniaTaskResourceDescriptor? Script { get; init; }

    /// <summary>自动任务是否支持；例如自动首领讨伐还没有收录的首领为 false。</summary>
    public bool IsSupported { get; init; } = true;

    /// <summary>圣遗物条目的唯一键；没有收录套装的秘境用秘境名称。</summary>
    /// <param name="name">套装名称或秘境名称。</param>
    /// <returns>唯一键。</returns>
    public static string GetArtifactKey(string name) => "artifact:" + name;

    /// <summary>是否由自动秘境执行。</summary>
    public bool IsDomain => Kind is QuickRunItemKind.Talent or QuickRunItemKind.WeaponMaterial or QuickRunItemKind.Artifact;

    /// <summary>是否由会战斗的独立任务执行：秘境、首领和地脉花，使用“打秘境和首领”的队伍。</summary>
    public bool IsCombat => IsDomain || Kind is QuickRunItemKind.Boss or QuickRunItemKind.LeyLine;

    /// <summary>是否由地图追踪路线执行。</summary>
    public bool IsRoute => Kind is QuickRunItemKind.Specialty or QuickRunItemKind.Monster or QuickRunItemKind.Mineral or QuickRunItemKind.Food;
}
