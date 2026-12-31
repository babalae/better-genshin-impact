using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Script.Repositories;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>选择默认路线方案，并从路线文件读取准确的队伍要求。</summary>
public static class QuickRunRouteSelector
{
    /// <summary>
    /// 选择路线方案：用户选过的优先；否则在不需要特定角色、或需要的角色已经指定过队伍的方案中，
    /// 取估算数量最多的，相同时取名称排序第一个。文件名没有写数量的按每条一个估算。
    /// </summary>
    /// <param name="item">条目。</param>
    /// <param name="selectedKey">用户选过的方案；没有选过时为 null。</param>
    /// <param name="resolver">按用途取队伍。</param>
    /// <returns>路线方案；没有路线时为 null。</returns>
    public static QuickRunRouteOption? Select(QuickRunItem item, string? selectedKey, QuickRunTeamResolver resolver)
        => item.Routes.FirstOrDefault(option => option.Key == selectedKey)
           ?? item.Routes
               .OrderByDescending(option => option.Needs.GetCharacters().All(need => resolver.GetCharacter(need) is not null))
               .ThenByDescending(option => option.Count ?? option.Routes.Count)
               .ThenBy(option => option.Name, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>读取路线文件中的动作。仓库标签没有元素采集，只有路线正文才准确。</summary>
    /// <param name="snapshot">仓库的当前内容。</param>
    /// <param name="routes">路线。</param>
    /// <returns>带准确要求的路线，顺序不变。</returns>
    public static IReadOnlyList<QuickRunRoute> ReadNeeds(ScriptRepositorySnapshot snapshot, IEnumerable<QuickRunRoute> routes)
        => routes.Select(route => route with { Needs = ReadNeeds(snapshot.ReadText("repo/" + route.Resource.RelativePath)) }).ToArray();

    /// <summary>从路线正文读取队伍要求。</summary>
    /// <param name="json">路线文件全文。</param>
    /// <returns>队伍要求。</returns>
    internal static QuickRunNeeds ReadNeeds(string json)
        => QuickRunNeedsExtensions.FromActions((JObject.Parse(json)["positions"] as JArray)?.OfType<JObject>()
            .Select(point => point.Value<string>("action")) ?? []);
}
