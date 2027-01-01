using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.AutoBoss;

/// <summary>
/// 前往 Boss 的单个执行步骤，描述"用哪种方式跑哪个文件"。
/// </summary>
public sealed class AutoBossStep
{
    /// <summary>步骤类型，取值见 <see cref="AutoBossStepType"/>。</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>路线文件相对 AutoBoss 资源根目录的路径。</summary>
    public string File { get; set; } = string.Empty;
}

/// <summary>
/// 前往 Boss 的步骤类型。
/// </summary>
public static class AutoBossStepType
{
    /// <summary>地图追踪寻路，交给 <see cref="AutoPathing.PathExecutor"/> 执行。</summary>
    public const string Pathing = "pathing";

    /// <summary>键鼠宏回放。</summary>
    public const string KeyMouse = "key_mouse";
}

/// <summary>
/// 领奖后重新靠近 Boss 的策略。
/// </summary>
public static class AutoBossReposition
{
    /// <summary>只跑前往路线最后一个路径点，再等待片刻。</summary>
    public const string LastPoint = "last_point";

    /// <summary>执行 <see cref="AutoBossRouteEntry.RepositionRoute"/> 指定的路线。</summary>
    public const string Route = "route";

    /// <summary>完整重跑前往步骤序列。</summary>
    public const string ReplayApproach = "replay_approach";
}

/// <summary>
/// 一个可讨伐 Boss 的清单条目：所属国家、前往步骤序列和战后重定位策略。
/// </summary>
public sealed class AutoBossRouteEntry
{
    /// <summary>Boss 名称，同时也是 UI 下拉的显示文本和寻路任务的标识。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Boss 所属国家，用于 UI 级联分组。</summary>
    public string Country { get; set; } = string.Empty;

    /// <summary>冒险之证讨伐页显示的首领名，为空时使用 <see cref="Name"/>。</summary>
    public string HandbookName { get; set; } = string.Empty;

    /// <summary>冒险之证首领列表中的头像图标相对 AutoBoss 资源根目录的路径。</summary>
    public string Icon { get; set; } = string.Empty;

    /// <summary>前往 Boss 的有序步骤序列，按顺序执行。</summary>
    public List<AutoBossStep> Approach { get; set; } = [];

    /// <summary>领奖后重新靠近 Boss 的策略，取值见 <see cref="AutoBossReposition"/>。</summary>
    public string Reposition { get; set; } = AutoBossReposition.LastPoint;

    /// <summary><see cref="AutoBossReposition.Route"/> 策略使用的路线路径。</summary>
    public string RepositionRoute { get; set; } = string.Empty;

    /// <summary>
    /// 取前往步骤里最后一个地图追踪步骤的路径。
    /// </summary>
    /// <returns>最后一个地图追踪步骤的路径。</returns>
    public string LastPathingFile()
    {
        return Approach
            .Last(step => AutoBossStepType.Pathing.Equals(step.Type, StringComparison.OrdinalIgnoreCase))
            .File;
    }
}

/// <summary>
/// AutoBoss 路线清单文件 <c>GameTask\AutoBoss\Assets\AutoBossRoutes.json</c> 的根节点。
/// </summary>
internal sealed class AutoBossRouteManifest
{
    public List<AutoBossRouteEntry> Bosses { get; set; } = [];
}

/// <summary>
/// 自动首领讨伐的 Boss 与路线清单。
/// </summary>
/// <remarks>
/// 清单同时描述前往步骤序列（<see cref="AutoBossRouteEntry.Approach"/>）和
/// 战后重定位策略（<see cref="AutoBossRouteEntry.Reposition"/>）。
/// </remarks>
public static class AutoBossRouteCatalog
{
    /// <summary>清单文件相对 AutoBoss 资源根目录的路径。</summary>
    public const string ManifestRelativePath = "AutoBossRoutes.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Lazy<AutoBossRouteManifest> Manifest = new(LoadManifest, true);

    private static IReadOnlyList<AutoBossRouteEntry>? _entries;
    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? _countryToBosses;
    private static IReadOnlyDictionary<string, AutoBossRouteEntry>? _entriesByName;
    private static IReadOnlyList<string>? _supportedBossNames;

    /// <summary>
    /// 清单中的全部 Boss 条目，顺序与清单文件一致。
    /// </summary>
    public static IReadOnlyList<AutoBossRouteEntry> Entries => _entries ??= Manifest.Value.Bosses;

    /// <summary>
    /// 按国家分组的 Boss 名称，分组顺序取国家在清单中首次出现的顺序，UI 级联下拉只展示这里配置的目标。
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> CountryToBosses =>
        _countryToBosses ??= BuildCountryToBosses();

    /// <summary>
    /// 所有支持的 Boss 名称扁平列表，顺序与 <see cref="Entries"/> 一致。
    /// </summary>
    public static IReadOnlyList<string> SupportedBossNames =>
        _supportedBossNames ??= Entries.Select(entry => entry.Name).ToList();

    /// <summary>
    /// 按 Boss 名称查找清单条目。
    /// </summary>
    /// <param name="bossName">Boss 名称。</param>
    /// <returns>找到时返回对应条目，否则返回 null。</returns>
    public static AutoBossRouteEntry? Find(string bossName)
    {
        _entriesByName ??= Entries.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        return _entriesByName.GetValueOrDefault(bossName);
    }

    /// <summary>
    /// 列出条目会用到的全部路线文件。
    /// </summary>
    /// <param name="entry">清单条目。</param>
    /// <returns>路线相对路径序列。</returns>
    public static IEnumerable<string> EnumerateRouteFiles(AutoBossRouteEntry entry)
    {
        foreach (var step in entry.Approach)
        {
            yield return step.File;
        }

        if (AutoBossReposition.Route.Equals(entry.Reposition, StringComparison.OrdinalIgnoreCase))
        {
            yield return entry.RepositionRoute;
        }
    }

    /// <summary>
    /// 读取清单文件。
    /// </summary>
    /// <returns>清单内容。</returns>
    private static AutoBossRouteManifest LoadManifest()
    {
        var path = AutoBossAssets.ResolvePath(ManifestRelativePath);
        return JsonSerializer.Deserialize<AutoBossRouteManifest>(File.ReadAllText(path), JsonOptions)!;
    }

    /// <summary>
    /// 按国家首次出现顺序把清单条目分组。
    /// </summary>
    /// <returns>国家到 Boss 名称列表的有序字典。</returns>
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildCountryToBosses()
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var entry in Entries)
        {
            if (!grouped.TryGetValue(entry.Country, out var bosses))
            {
                bosses = [];
                grouped[entry.Country] = bosses;
                order.Add(entry.Country);
            }

            bosses.Add(entry.Name);
        }

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var country in order)
        {
            result[country] = grouped[country];
        }

        return result;
    }
}
