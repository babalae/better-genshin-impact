using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Cultivation;

/// <summary>
/// 米哈游养成计算器的接口地址和内容解析，提供角色、武器和养成材料的图片。图片是游戏原图：透明底，大小一致，没有星级条。
/// 只读取公开内容，不需要登录，也不携带任何用户信息。取法必须与 <c>Build/Scripts/update-cultivation-data.ps1</c> 一致。
/// </summary>
internal static class MihoyoCalculator
{
    /// <summary>接口地址的共同开头。</summary>
    private const string BaseUrl = "https://api-takumi.mihoyo.com/event/e20200928calculate/";

    /// <summary>来源页。请求必须带上它，否则接口返回 403。</summary>
    public static readonly Uri Referrer = new("https://act.mihoyo.com/");

    /// <summary>试算地址，结果中列出用到的全部材料。</summary>
    public const string ComputeUrl = BaseUrl + "v3/batch_compute";

    /// <summary>列表请求的内容，一次取回全部。</summary>
    public const string ListBody = """{"page":1,"size":1000}""";

    /// <summary>一次试算的数量，太多时接口会报错。</summary>
    public const int BatchSize = 8;

    /// <summary>角色或武器的列表地址。</summary>
    /// <param name="section">角色或武器。</param>
    /// <returns>完整地址。</returns>
    public static string GetListUrl(WikiSection section) => BaseUrl + (section == WikiSection.Characters ? "v1/avatar/list" : "v1/weapon/list");

    /// <summary>试算请求的内容。</summary>
    /// <param name="plans">要试算的角色和武器，不超过 <see cref="BatchSize"/> 个。</param>
    /// <returns>JSON。</returns>
    public static string GetComputeBody(IEnumerable<JObject> plans) => new JObject { ["items"] = new JArray(plans) }.ToString(Formatting.None);

    /// <summary>解析角色或武器的列表。</summary>
    /// <param name="json">接口返回的全文。</param>
    /// <returns>以名称索引；接口报错时为空。</returns>
    /// <exception cref="JsonException">内容不是 JSON 对象。</exception>
    public static Dictionary<string, CalculatorItem> ParseList(string json)
    {
        var items = new Dictionary<string, CalculatorItem>(StringComparer.Ordinal);
        foreach (var item in JObject.Parse(json).SelectTokens("data.list[*]").OfType<JObject>())
            if (item.Value<string>("name") is { Length: > 0 } name && item.Value<string>("icon") is { Length: > 0 } icon)
                items.TryAdd(name, new CalculatorItem(icon, CreatePlan(item)));
        return items;
    }

    /// <summary>解析试算结果中的材料。</summary>
    /// <param name="json">接口返回的全文。</param>
    /// <returns>材料名称与图片地址；接口报错时为空。</returns>
    /// <exception cref="JsonException">内容不是 JSON 对象。</exception>
    public static Dictionary<string, string> ParseMaterials(string json)
    {
        var icons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in JObject.Parse(json).SelectTokens("data.overall_consume[*]").OfType<JObject>())
            if (item.Value<string>("name") is { Length: > 0 } name && item.Value<string>("icon") is { Length: > 0 } icon)
                icons.TryAdd(name, icon);
        return icons;
    }

    /// <summary>从 1 级到满级的试算内容；只有武器带有武器星级，只能升 1 级的天赋是固有天赋，不需要材料。</summary>
    private static JObject CreatePlan(JObject item) => item.ContainsKey("weapon_level")
        ? new JObject { ["weapon"] = new JObject { ["id"] = item["id"], ["level_current"] = 1, ["level_target"] = item["max_level"] } }
        : new JObject
        {
            ["avatar_id"] = item["id"], ["element_attr_id"] = item["element_attr_id"],
            ["avatar_level_current"] = 1, ["avatar_level_target"] = item["max_level"],
            ["skill_list"] = new JArray(item.SelectTokens("skill_list[*]").Where(skill => skill.Value<int>("max_level") > 1)
                .Select(skill => new JObject { ["id"] = skill["group_id"], ["level_current"] = 1, ["level_target"] = skill["max_level"] }))
        };
}

/// <summary>养成计算器中的一个角色或武器。</summary>
/// <param name="Icon">图片地址。</param>
/// <param name="Plan">从 1 级到满级的试算内容，用来查询它用到的材料。</param>
internal sealed record CalculatorItem(string Icon, JObject Plan);
