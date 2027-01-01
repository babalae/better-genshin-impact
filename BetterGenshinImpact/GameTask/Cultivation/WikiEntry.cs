using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Cultivation;

/// <summary>米游社观测枢中用到的图鉴分类，数值是列表接口的频道编号。</summary>
internal enum WikiSection
{
    /// <summary>角色。</summary>
    Characters = 25,

    /// <summary>武器。</summary>
    Weapons = 5,

    /// <summary>圣遗物套装。</summary>
    Artifacts = 218,

    /// <summary>背包中的素材、特产、食材和矿石。</summary>
    Materials = 13,

    /// <summary>怪物与首领。</summary>
    Enemies = 6
}

/// <summary>观测枢的一个词条，只保留用到的内容。内置资料、联网结果和本机缓存使用相同的格式。</summary>
internal sealed record WikiEntry
{
    /// <summary>词条编号，按建立的先后递增，因此也是内容上线的先后。</summary>
    [JsonProperty("id")]
    public int Id { get; init; }

    /// <summary>图标地址。角色、武器、圣遗物和养成材料取自养成计算器，没有收录时为 null；其余取自观测枢。</summary>
    [JsonProperty("icon")]
    public string? Icon { get; init; }

    /// <summary>角色词条顶部的横幅图片地址，只有角色有；来自词条页。</summary>
    [JsonProperty("banner")]
    public string? Banner { get; init; }

    /// <summary>首次祈愿的日期，只有内置的角色资料有；观测枢没有这项文字资料，由生成脚本补充。</summary>
    [JsonProperty("release")]
    public DateOnly? Release { get; init; }

    /// <summary>筛选标签，例如“星级/五星”“获取方式/首领敌人掉落”。</summary>
    [JsonProperty("tags")]
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>角色或武器用到的全部材料名称，来自词条页。</summary>
    [JsonProperty("materials")]
    public IReadOnlyList<string> Materials { get; init; } = [];

    /// <summary>首领材料和周本材料的获得方式，来自词条页。</summary>
    [JsonProperty("source")]
    public string? Source { get; init; }
}
