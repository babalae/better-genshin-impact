using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Cultivation;

/// <summary>
/// 米游社观测枢（官方 WIKI）的接口地址和内容解析，只读取公开词条，不携带任何用户信息。
/// 列表和词条的取法必须与 <c>Build/Scripts/update-cultivation-data.ps1</c> 一致。
/// </summary>
internal static partial class MihoyoWiki
{
    /// <summary>首领掉落的材料所带的标签。</summary>
    public const string BossTag = "获取方式/首领敌人掉落";

    /// <summary>周本掉落的材料所带的标签。</summary>
    public const string WeeklyTag = "获取方式/征讨领域掉落";

    /// <summary>在野外采集的特产、食材所带的标签。</summary>
    public const string GatherTag = "获取方式/地图探索";

    /// <summary>
    /// 摩拉的词条。它在背包中属于贵重道具，不在素材分类里；带有“首领掉落”等标签，也不能混入素材，否则会被当成突破材料。
    /// </summary>
    public static readonly WikiEntry Mora = new()
    {
        Id = 5565, Tags = ["星级/三星"],
        Icon = "https://act-webstatic.mihoyo.com/hk4e/e20200928calculate/item_icon/67c7f6c8/fb7fc53d0cdd0ddeefda020fb16f92e7.png"
    };

    /// <summary>背包道具类型标签的开头。</summary>
    private const string ItemTypeTag = "道具类型/";

    /// <summary>词条页中列出材料的组件：角色突破、角色天赋、武器突破。</summary>
    private static readonly string[] MaterialComponents = ["role_ascension", "role_talent", "equipment_growth_info"];

    /// <summary>一个分类全部词条的列表地址，一次返回全部内容。</summary>
    /// <param name="section">分类。</param>
    /// <returns>完整地址。</returns>
    public static string GetListUrl(WikiSection section)
        => $"https://api-static.mihoyo.com/common/blackboard/ys_obc/v1/home/content/list?app_sn=ys_obc&channel_id={(int)section}";

    /// <summary>一个词条页的地址。</summary>
    /// <param name="id">词条编号。</param>
    /// <returns>完整地址。</returns>
    public static string GetDetailUrl(int id)
        => $"https://api-takumi-static.mihoyo.com/hoyowiki/genshin/wapi/entry_page?app_sn=ys_obc&entry_page_id={id}";

    /// <summary>小图短边的像素数，缩放 175% 时卡片仍然清晰。</summary>
    public const int ThumbnailSize = 192;

    /// <summary>卡片中使用的小图：短边最多 <see cref="ThumbnailSize"/> 像素，每张十几 KB；原图更小时不会放大。养成计算器的图片同样适用。</summary>
    /// <param name="icon">原图地址。</param>
    /// <returns>小图地址。</returns>
    public static string GetThumbnailUrl(string icon) => $"{icon}?x-oss-process=image/resize,s_{ThumbnailSize}/format,webp";

    /// <summary>角色页的横幅：保持原来的大小，只转换格式以减小下载量。</summary>
    /// <param name="banner">原图地址。</param>
    /// <returns>横幅地址。</returns>
    public static string GetBannerUrl(string banner) => banner + "?x-oss-process=image/format,webp";

    /// <summary>解析一个分类的列表；同名词条只保留第一个。</summary>
    /// <param name="section">分类。</param>
    /// <param name="json">接口返回的全文。</param>
    /// <returns>以名称索引的词条；接口报错或格式改变时为空。</returns>
    /// <exception cref="JsonException">内容不是 JSON 对象。</exception>
    public static Dictionary<string, WikiEntry> ParseList(WikiSection section, string json)
    {
        var entries = new Dictionary<string, WikiEntry>(StringComparer.Ordinal);
        foreach (var item in JObject.Parse(json).SelectTokens("data.list[*].list[*]"))
        {
            var name = item.Value<string>("title")?.Trim() ?? "";
            // 主角按元素和性别各有一页，天赋书也不固定，不作为可以培养的角色列出
            if (section == WikiSection.Characters && name.Contains('·')) continue;
            var tags = ReadTags(section, item.Value<string>("ext"));
            if (name.Length == 0 || !int.TryParse(item.Value<string>("content_id"), out var id)
                || section == WikiSection.Materials && !IsMaterial(tags)) continue;
            entries.TryAdd(name, new WikiEntry { Id = id, Icon = HasCalculatorIcon(section, tags) ? null : item.Value<string>("icon"), Tags = tags });
        }

        return entries;
    }

    /// <summary>把词条页中的材料、获得方式与横幅补充到列表词条。</summary>
    /// <param name="entry">列表中的词条。</param>
    /// <param name="json">词条页接口返回的全文。</param>
    /// <returns>补充后的词条。</returns>
    /// <exception cref="JsonException">内容不是 JSON 对象。</exception>
    public static WikiEntry ParseDetail(WikiEntry entry, string json)
    {
        // 组件内容是写成字符串的 JSON；材料名称有“字段”和“富文本属性”两种写法
        var components = JObject.Parse(json).SelectTokens("data.page.modules[*].components[*]")
            .Select(item => (Id: item.Value<string>("component_id"), Data: item.Value<string>("data") ?? "")).ToArray();
        var materials = components.Where(item => MaterialComponents.Contains(item.Id))
            .SelectMany(item => MaterialRegex().Matches(item.Data)).Select(match => match.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var source = components.Where(item => item.Id == "material_base_info")
            .Select(item => JObject.Parse(item.Data).SelectToken("materials.value")?.ToString()).FirstOrDefault();
        var banner = components.Where(item => item.Id == "role_base_info")
            .Select(item => JObject.Parse(item.Data).Value<string>("avatar_pc")).FirstOrDefault();
        return entry with { Materials = materials, Banner = string.IsNullOrEmpty(banner) ? null : banner, Source = source is null ? null : WebUtility.HtmlDecode(TagRegex().Replace(source, "")).Trim() };
    }

    /// <summary>
    /// 是否使用养成计算器的图片：角色、武器、圣遗物、养成材料和特产。观测枢的这些图片是手工截图，带有底色和星级条，大小也不一致，因此不使用；
    /// 矿物、食材和敌人计算器没有收录，使用观测枢的图片。
    /// </summary>
    private static bool HasCalculatorIcon(WikiSection section, string[] tags)
        => section is WikiSection.Characters or WikiSection.Weapons or WikiSection.Artifacts
           || section == WikiSection.Materials && tags.Any(tag => CalculatorTypeRegex().IsMatch(tag));

    /// <summary>读取筛选标签；没有填写时为空。</summary>
    private static string[] ReadTags(WikiSection section, string? ext)
    {
        if (string.IsNullOrEmpty(ext)) return [];
        var text = JObject.Parse(ext).SelectToken($"c_{(int)section}.filter.text")?.ToString();
        return string.IsNullOrEmpty(text) ? [] : JArray.Parse(text).Values<string>().OfType<string>().ToArray();
    }

    /// <summary>背包分类中只保留素材、特产、食材和矿石，去掉占大多数的任务道具；没有填写类型的新材料按能否采集判断。</summary>
    private static bool IsMaterial(string[] tags)
    {
        var types = tags.Where(tag => tag.StartsWith(ItemTypeTag, StringComparison.Ordinal)).ToArray();
        return types.Length == 0 ? tags.Contains(GatherTag) : types.Any(type => MaterialTypeRegex().IsMatch(type));
    }

    /// <summary>匹配组件内容中的材料名称。</summary>
    [GeneratedRegex("""(?:"nickname":"|data-entry-name=\\")([^"\\]+)""")]
    private static partial Regex MaterialRegex();

    /// <summary>匹配富文本标签。</summary>
    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    /// <summary>匹配需要保留的道具类型。</summary>
    [GeneratedRegex("素材|特产|食材|矿石")]
    private static partial Regex MaterialTypeRegex();

    /// <summary>匹配养成计算器中有图片的道具类型。</summary>
    [GeneratedRegex("^道具类型/(?:角色.*素材|武器突破素材|.+地区特产)$")]
    private static partial Regex CalculatorTypeRegex();
}
