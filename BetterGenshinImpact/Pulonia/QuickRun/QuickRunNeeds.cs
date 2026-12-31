using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>路线对队伍的要求：途中是否战斗，需要哪些特定角色。</summary>
[Flags]
public enum QuickRunNeeds
{
    /// <summary>没有特别要求。</summary>
    None = 0,

    /// <summary>途中要战斗。</summary>
    Fight = 1,

    /// <summary>需要纳西妲。</summary>
    Nahida = 2,

    /// <summary>需要能挖矿的角色。</summary>
    Mining = 4,

    /// <summary>需要莉奈娅（专用挖矿动作）。</summary>
    Linnea = 8,

    /// <summary>需要能进行水元素采集的角色。</summary>
    Hydro = 16,

    /// <summary>需要能进行雷元素采集的角色。</summary>
    Electro = 32,

    /// <summary>需要能进行风元素采集的角色。</summary>
    Anemo = 64,

    /// <summary>需要能进行火元素采集的角色。</summary>
    Pyro = 128
}

/// <summary>队伍要求的读取与说明。</summary>
public static class QuickRunNeedsExtensions
{
    /// <summary>需要特定角色的要求及其说明，顺序就是界面显示顺序。</summary>
    private static readonly (QuickRunNeeds Need, string Text)[] CharacterNeeds =
    [
        (QuickRunNeeds.Nahida, "纳西妲"),
        (QuickRunNeeds.Mining, "能挖矿的角色"),
        (QuickRunNeeds.Linnea, "莉奈娅"),
        (QuickRunNeeds.Hydro, "水元素角色"),
        (QuickRunNeeds.Electro, "雷元素角色"),
        (QuickRunNeeds.Anemo, "风元素角色"),
        (QuickRunNeeds.Pyro, "火元素角色")
    ];

    /// <summary>全部特定角色要求。</summary>
    public static IReadOnlyList<QuickRunNeeds> AllCharacters { get; } = CharacterNeeds.Select(item => item.Need).ToArray();

    /// <summary>逐项列出需要特定角色的要求，不含战斗。</summary>
    /// <param name="needs">路线的要求。</param>
    /// <returns>单项要求。</returns>
    public static IReadOnlyList<QuickRunNeeds> GetCharacters(this QuickRunNeeds needs)
        => AllCharacters.Where(item => needs.HasFlag(item)).ToArray();

    /// <summary>说明需要哪些角色，例如“纳西妲、能挖矿的角色”。</summary>
    /// <param name="needs">路线的要求。</param>
    /// <returns>说明；不需要特定角色时为空字符串。</returns>
    public static string DescribeCharacters(this QuickRunNeeds needs)
        => string.Join("、", CharacterNeeds.Where(item => needs.HasFlag(item.Need)).Select(item => item.Text));

    /// <summary>按脚本仓库的标签判断；标签没有元素采集，列表中只能看出战斗、纳西妲和挖矿。</summary>
    /// <param name="tags">路线标签。</param>
    /// <returns>标签能看出的要求。</returns>
    public static QuickRunNeeds FromTags(IEnumerable<string> tags) => tags.Aggregate(QuickRunNeeds.None, (needs, tag) => needs | tag switch
    {
        "战斗" => QuickRunNeeds.Fight,
        "纳西妲" => QuickRunNeeds.Nahida,
        "挖矿" => QuickRunNeeds.Mining,
        _ => QuickRunNeeds.None
    });

    /// <summary>按路线文件中的动作判断，这是准确结果。</summary>
    /// <param name="actions">路线中出现的动作码。</param>
    /// <returns>路线的要求。</returns>
    public static QuickRunNeeds FromActions(IEnumerable<string?> actions) => actions.Aggregate(QuickRunNeeds.None, (needs, action) => needs | action switch
    {
        "fight" => QuickRunNeeds.Fight,
        "nahida_collect" => QuickRunNeeds.Nahida,
        "mining" => QuickRunNeeds.Mining,
        "linnea_mining" => QuickRunNeeds.Linnea,
        "hydro_collect" => QuickRunNeeds.Hydro,
        "electro_collect" => QuickRunNeeds.Electro,
        "anemo_collect" => QuickRunNeeds.Anemo,
        "pyro_collect" => QuickRunNeeds.Pyro,
        _ => QuickRunNeeds.None
    });
}
