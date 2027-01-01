using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>
/// 一个账号的快速运行保存的内容：<c>User/Pulonia/accounts/&lt;账号 ID&gt;/quick-run.json</c>。
/// 全部是用户的选择和使用记录，删除后只会重新询问，不影响任务计划。
/// </summary>
public sealed class QuickRunSettings
{
    /// <summary>当前支持的格式版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>最近运行最多保留的条数，固定的不计入。</summary>
    public const int MaxRecentCount = 20;

    /// <summary>格式版本，不同时拒绝读取。</summary>
    [JsonProperty("schema_version", Required = Required.Always)]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>运行过或修改过设置的条目，以条目唯一键索引。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, QuickRunEntry> Entries { get; set; } = [];

    /// <summary>各用途使用的队伍。</summary>
    public QuickRunTeamSettings Teams { get; set; } = new();

    /// <summary>为角色选过的武器和圣遗物，以角色名称索引。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, QuickRunCharacterChoice> Characters { get; set; } = [];

    /// <summary>收藏的角色名称，后收藏的在前。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> FavoriteCharacters { get; set; } = [];

    /// <summary>收藏的武器名称，后收藏的在前。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> FavoriteWeapons { get; set; } = [];

    /// <summary>取得条目的设置；没有时新建并加入。</summary>
    /// <param name="key">条目唯一键。</param>
    /// <returns>条目设置。</returns>
    public QuickRunEntry GetOrAddEntry(string key)
    {
        if (!Entries.TryGetValue(key, out var entry))
            Entries[key] = entry = new QuickRunEntry();
        return entry;
    }
}

/// <summary>一个条目的使用记录和设置；没有设置的项使用默认值。</summary>
public sealed class QuickRunEntry
{
    /// <summary>上次显示的名称；仓库中已经找不到对应内容时用它显示。</summary>
    public string? Name { get; set; }

    /// <summary>是否固定在首页。</summary>
    public bool IsPinned { get; set; }

    /// <summary>最近一次运行时间；只改过设置、没有运行过时为 null。</summary>
    public DateTimeOffset? LastRunAt { get; set; }

    /// <summary>选用的路线方案，取自 <see cref="QuickRunRouteOption.Key"/>；为空时自动选择。</summary>
    public string? RouteOption { get; set; }

    /// <summary>这一条单独选择的队伍，只用于路线；为空时按用途取队伍。</summary>
    public QuickRunTeamChoice? Team { get; set; }

    /// <summary>没刷新的路线是否也跑，只用于路线。</summary>
    public bool IgnoresCooldown { get; set; }

    /// <summary>相对默认值修改过的任务参数：秘境和首领为任务参数，脚本为脚本自己的设置；没有修改时为 null。</summary>
    public JObject? Parameters { get; set; }

    /// <summary>脚本的设置是否已经打开确认过。</summary>
    public bool IsConfirmed { get; set; }

    /// <summary>清除设置，保留固定和运行记录。</summary>
    public void ResetOptions()
    {
        RouteOption = null;
        Team = null;
        IgnoresCooldown = false;
        Parameters = null;
    }
}

/// <summary>为一个角色选过的武器和圣遗物。</summary>
public sealed class QuickRunCharacterChoice
{
    /// <summary>武器名称；没有选过时为 null。</summary>
    public string? Weapon { get; set; }

    /// <summary>圣遗物套装名称；没有选过时为 null。</summary>
    public string? Artifact { get; set; }
}
