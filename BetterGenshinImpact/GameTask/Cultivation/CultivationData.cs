using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Cultivation;

/// <summary>
/// 一份不可变的养成资料：角色与武器需要哪些材料、材料从哪里来，以及图标和上线先后。只描述“需要什么”，不涉及怎么执行。
/// 由观测枢的词条整理得到，内置资料和联网结果使用相同的整理方法。
/// </summary>
public sealed partial class CultivationData
{
    /// <summary>内置养成资料的资源名，由 update-cultivation-data.ps1 生成。</summary>
    private const string DataResourceName = "BetterGenshinImpact.Resources.Cultivation.cultivation-data.json";

    /// <summary>内置怪物掉落对照表的资源名，由人工维护。</summary>
    private const string MonsterResourceName = "BetterGenshinImpact.Resources.Cultivation.monster-routes.json";

    /// <summary>延迟读取的内置资料。</summary>
    private static readonly Lazy<CultivationData> LazyBuiltIn = new(LoadBuiltIn);

    /// <summary>全部地区，后开放的在前；各处按地区分组时使用这个顺序。</summary>
    public static IReadOnlyList<string> Regions { get; } = ["至冬", "挪德卡莱", "纳塔", "枫丹", "须弥", "稻妻", "璃月", "蒙德"];

    /// <summary>随程序发布的资料，没有网络时使用。</summary>
    public static CultivationData BuiltIn => LazyBuiltIn.Value;

    /// <summary>各分类的词条，以名称索引。</summary>
    private readonly IReadOnlyDictionary<WikiSection, IReadOnlyDictionary<string, WikiEntry>> _sections;

    /// <summary>全部分类合并后的词条，用于按名称查找图标和上线先后；同名时前面的分类优先。</summary>
    private readonly Dictionary<string, WikiEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>怪物掉落材料到系列名称的对应。</summary>
    private readonly Dictionary<string, string> _seriesByItem;

    /// <summary>角色资料，按名称查找；没有养成资料的角色不在其中。</summary>
    public IReadOnlyDictionary<string, CultivationCharacter> Characters { get; }

    /// <summary>武器资料，按名称查找；没有秘境材料的武器不在其中。</summary>
    public IReadOnlyDictionary<string, CultivationWeapon> Weapons { get; }

    /// <summary>首领材料和周本材料的来源，例如“水晶石核”→“无相之风”、“北风之尾”→“北风狼”。</summary>
    public IReadOnlyDictionary<string, string> MaterialSources { get; }

    /// <summary>怪物掉落系列与路线目录的对照表，按系列名称查找。</summary>
    public IReadOnlyDictionary<string, CultivationMonsterSeries> MonsterSeries { get; }

    /// <summary>整理词条。</summary>
    /// <param name="sections">各分类的词条。</param>
    /// <param name="monsterSeries">怪物掉落对照表。</param>
    private CultivationData(IReadOnlyDictionary<WikiSection, IReadOnlyDictionary<string, WikiEntry>> sections,
        IReadOnlyDictionary<string, CultivationMonsterSeries> monsterSeries)
    {
        _sections = sections;
        MonsterSeries = monsterSeries;
        _seriesByItem = monsterSeries.Values.SelectMany(series => series.Items.Select(item => (item, series.Series)))
            .ToDictionary(item => item.item, item => item.Series, StringComparer.Ordinal);

        // 1. 按名称合并；首领词条常带别名（“无相之雷 阿莱夫”“纯水精灵·洛蒂娅”），再用别名前的部分补充一次
        foreach (var section in new[] { WikiSection.Characters, WikiSection.Weapons, WikiSection.Artifacts, WikiSection.Materials, WikiSection.Enemies })
            foreach (var (name, entry) in GetEntries(section))
                _entries.TryAdd(name, entry);
        foreach (var (name, entry) in GetEntries(WikiSection.Enemies))
            _entries.TryAdd(name.Split(' ', '·')[0], entry);
        _entries.TryAdd("摩拉", MihoyoWiki.Mora);

        // 2. 整理出角色、武器和材料来源；没有有用内容的词条忽略
        Characters = GetEntries(WikiSection.Characters).Select(item => CreateCharacter(item.Key, item.Value)).OfType<CultivationCharacter>()
            .ToDictionary(item => item.Name, StringComparer.Ordinal);
        Weapons = GetEntries(WikiSection.Weapons).Select(item => CreateWeapon(item.Key, item.Value)).OfType<CultivationWeapon>()
            .ToDictionary(item => item.Name, StringComparer.Ordinal);
        MaterialSources = GetEntries(WikiSection.Materials)
            .Select(item => (item.Key, Match: SourceRegex().Match(item.Value.Source ?? ""))).Where(item => item.Match.Success)
            .ToDictionary(item => item.Key, item => item.Match.Groups["name"].Value.Trim(), StringComparer.Ordinal);
    }

    /// <summary>内容上线的先后，数值大的后上线。由多个名称组成的条目取最早的一个，避免后来重建的词条把旧内容排到前面。</summary>
    /// <param name="names">材料、套装或首领的名称。</param>
    /// <returns>先后顺序；没有收录时为 0。</returns>
    public int GetOrder(IEnumerable<string> names)
        => names.Select(name => _entries.TryGetValue(name, out var entry) ? entry.Id : 0).Where(id => id > 0).DefaultIfEmpty().Min();

    /// <summary>依次按名称查找图标，返回第一个找到的。</summary>
    /// <param name="names">名称，最合适的在前。</param>
    /// <returns>小图地址；没有收录时为 null。</returns>
    public string? FindIcon(IEnumerable<string> names)
        => FindWithIcon(names) is { } entry ? GetIcon(entry) : null;

    /// <summary>与 <see cref="FindIcon"/> 同一个词条的稀有度。</summary>
    /// <param name="names">名称，最合适的在前。</param>
    /// <returns>1 到 5；没有收录或没有稀有度时为 0。</returns>
    public int FindRarity(IEnumerable<string> names) => FindWithIcon(names) is { } entry ? ReadRarity(entry) : 0;

    /// <summary>材料所在的地区，例如特产“幽光星星”是枫丹。</summary>
    /// <param name="name">材料名称。</param>
    /// <returns>取自 <see cref="Regions"/>；没有收录或不分地区时为空字符串。</returns>
    public string GetRegion(string name) => _entries.TryGetValue(name, out var entry) ? ReadRegion(entry) : "";

    /// <summary>材料是否只由精英敌人掉落。</summary>
    /// <param name="name">材料名称。</param>
    /// <returns>普通敌人也掉落，或没有收录时为 false。</returns>
    public bool IsEliteDrop(string name) => _entries.TryGetValue(name, out var entry)
        && entry.Tags.Contains("获取方式/精英敌人掉落") && !entry.Tags.Contains("获取方式/普通敌人掉落");

    /// <summary>各档材料的系列名，也就是共同的开头，例如“今昔剧画之恶尉”等四种材料的“今昔剧画”。</summary>
    /// <param name="items">同一系列的材料名称。</param>
    /// <returns>系列名。</returns>
    public static string GetSeriesName(IReadOnlyList<string> items)
    {
        var length = Enumerable.Range(0, items.Min(item => item.Length)).TakeWhile(i => items.All(item => item[i] == items[0][i])).Count();
        var prefix = items[0][..length];
        // “漆黑陨铁的一粒、的一片”的共同开头多一个字，截到最后一个“的”或“之”
        var end = prefix.LastIndexOfAny(['的', '之']);
        return end > 0 ? prefix[..end] : prefix;
    }

    /// <summary>
    /// 用联网取得的词条更新资料：补充新词条，已有词条只更新标签，保留编号、图标、材料与日期；不删除已有词条，结果不完整时也不会丢失内容。
    /// </summary>
    /// <param name="section">分类。</param>
    /// <param name="entries">以名称索引的词条。</param>
    /// <returns>更新后的资料。</returns>
    internal CultivationData Merge(WikiSection section, IReadOnlyDictionary<string, WikiEntry> entries)
    {
        var merged = new Dictionary<string, WikiEntry>(GetEntries(section), StringComparer.Ordinal);
        foreach (var (name, entry) in entries)
            merged[name] = merged.TryGetValue(name, out var current)
                ? current with
                {
                    Icon = current.Icon ?? entry.Icon, Banner = entry.Banner ?? current.Banner, Tags = entry.Tags.Count > 0 ? entry.Tags : current.Tags,
                    Materials = entry.Materials.Count > 0 ? entry.Materials : current.Materials, Source = entry.Source ?? current.Source
                }
                : entry;
        return new CultivationData(new Dictionary<WikiSection, IReadOnlyDictionary<string, WikiEntry>>(_sections) { [section] = merged }, MonsterSeries);
    }

    /// <summary>自己或所用材料还没有图标的角色或武器，需要从养成计算器补充。圣遗物套装随程序内置的秘境资料增加，图标由生成脚本补充，不在运行时查询。</summary>
    /// <param name="section">角色或武器。</param>
    /// <returns>名称。</returns>
    internal IReadOnlyList<string> GetNamesWithoutIcon(WikiSection section)
    {
        var materials = GetEntries(WikiSection.Materials);
        return [.. GetEntries(section).Where(item => item.Value.Icon is null
            || item.Value.Materials.Any(name => materials.TryGetValue(name, out var material) && material.Icon is null)).Select(item => item.Key)];
    }

    /// <summary>补充图标：只填写还没有图标的词条，资料中没有的名称忽略。</summary>
    /// <param name="icons">名称与图标地址。</param>
    /// <returns>更新后的资料。</returns>
    internal CultivationData WithIcons(IReadOnlyDictionary<string, string> icons)
        => new(_sections.ToDictionary(section => section.Key, section => (IReadOnlyDictionary<string, WikiEntry>)section.Value.ToDictionary(item => item.Key,
            item => item.Value.Icon is null && icons.TryGetValue(item.Key, out var icon) ? item.Value with { Icon = icon } : item.Value, StringComparer.Ordinal)), MonsterSeries);

    /// <summary>还没有读取词条页的新内容：内置资料中没有的角色和武器，以及不知道来源的首领材料和周本材料。</summary>
    /// <returns>分类、名称与词条。</returns>
    internal IReadOnlyList<(WikiSection Section, string Name, WikiEntry Entry)> GetMissingDetails()
        => [.. new[] { WikiSection.Characters, WikiSection.Weapons, WikiSection.Materials }
            .SelectMany(section => GetEntries(section).Where(item => !BuiltIn.GetEntries(section).ContainsKey(item.Key)
                    && (section == WikiSection.Materials ? IsBossMaterial(item.Value) && item.Value.Source is null : item.Value.Materials.Count == 0))
                .Select(item => (section, item.Key, item.Value)))];

    /// <summary>一个分类的词条。</summary>
    private IReadOnlyDictionary<string, WikiEntry> GetEntries(WikiSection section)
        => _sections.GetValueOrDefault(section) ?? new Dictionary<string, WikiEntry>();

    /// <summary>整理一个角色；天赋书、特产和首领材料都没有时视为没有养成资料。</summary>
    private CultivationCharacter? CreateCharacter(string name, WikiEntry entry)
    {
        var materials = GetEntries(WikiSection.Materials);
        var talent = entry.Materials.Select(item => TalentRegex().Match(item)).FirstOrDefault(match => match.Success)?.Groups[1].Value;
        var specialty = FindByTag(MihoyoWiki.GatherTag);
        var boss = FindByTag(MihoyoWiki.BossTag);
        if (talent is null && specialty is null && boss is null) return null;
        return new CultivationCharacter(name, ReadRarity(entry), ReadTag(entry, "元素/"), ReadTag(entry, "武器/"), talent,
            FindByTag(MihoyoWiki.WeeklyTag), FindMonsterSeries(entry), specialty, boss, entry.Release, entry.Id, GetIcon(entry),
            ReadRegion(entry), string.IsNullOrEmpty(entry.Banner) ? null : MihoyoWiki.GetBannerUrl(entry.Banner));

        // 怪物掉落和晶石也可能带有首领或采集标签，先排除
        string? FindByTag(string tag) => entry.Materials.FirstOrDefault(item => !_seriesByItem.ContainsKey(item)
            && materials.TryGetValue(item, out var material) && material.Tags.Contains(tag) && !material.Tags.Contains("道具类型/角色突破素材"));
    }

    /// <summary>整理一把武器；没有秘境材料的忽略。</summary>
    private CultivationWeapon? CreateWeapon(string name, WikiEntry entry)
    {
        var materials = GetEntries(WikiSection.Materials);
        var items = entry.Materials.Where(item => materials.TryGetValue(item, out var material) && material.Tags.Contains("道具类型/武器突破素材")).ToArray();
        return items.Length == 0 ? null : new CultivationWeapon(name, ReadRarity(entry), ReadTag(entry, "武器类型/"), GetSeriesName(items),
            FindMonsterSeries(entry), entry.Id, GetIcon(entry));
    }

    /// <summary>词条用到的怪物掉落系列，相同的只列一次。</summary>
    private string[] FindMonsterSeries(WikiEntry entry)
        => entry.Materials.Select(item => _seriesByItem.GetValueOrDefault(item)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>是否为首领材料或周本材料。</summary>
    private static bool IsBossMaterial(WikiEntry entry) => entry.Tags.Contains("道具类型/角色培养素材")
        && (entry.Tags.Contains(MihoyoWiki.BossTag) || entry.Tags.Contains(MihoyoWiki.WeeklyTag));

    /// <summary>依次按名称查找，返回第一个有图标的词条。</summary>
    private WikiEntry? FindWithIcon(IEnumerable<string> names)
        => names.Select(name => _entries.GetValueOrDefault(name)).FirstOrDefault(entry => !string.IsNullOrEmpty(entry?.Icon));

    /// <summary>小图地址；词条没有图标时为 null。</summary>
    private static string? GetIcon(WikiEntry entry) => string.IsNullOrEmpty(entry.Icon) ? null : MihoyoWiki.GetThumbnailUrl(entry.Icon);

    /// <summary>读取标签的值，例如“元素/水”中的“水”；没有填写时为空字符串。</summary>
    private static string ReadTag(WikiEntry entry, string prefix)
        => entry.Tags.FirstOrDefault(tag => tag.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..] ?? "";

    /// <summary>读取稀有度；角色写作“星级/五星”，武器写作“武器星级/五星”，圣遗物有几个时取最高的，“星级/无”为 0。</summary>
    private static int ReadRarity(WikiEntry entry)
        => entry.Tags.Where(tag => tag.Contains("星级/")).Select(tag => "一二三四五".IndexOf(tag[^2]) + 1).DefaultIfEmpty().Max();

    /// <summary>读取地区；角色写作“地区/枫丹廷”，特产写作“道具类型/枫丹地区特产”，都以地区名开头。</summary>
    private static string ReadRegion(WikiEntry entry) => Regions.FirstOrDefault(region => entry.Tags.Any(tag =>
        tag.StartsWith("地区/" + region, StringComparison.Ordinal) || tag.StartsWith("道具类型/" + region, StringComparison.Ordinal))) ?? "";

    /// <summary>读取内置资料与对照表。</summary>
    private static CultivationData LoadBuiltIn()
    {
        var monsters = ReadResource<List<CultivationMonsterSeries>>(MonsterResourceName);
        var sections = ReadResource<Dictionary<WikiSection, IReadOnlyDictionary<string, WikiEntry>>>(DataResourceName);
        return new CultivationData(sections, monsters.ToDictionary(item => item.Series, StringComparer.Ordinal));
    }

    /// <summary>读取内嵌的 JSON 资源。</summary>
    private static T ReadResource<T>(string name)
    {
        using var stream = typeof(CultivationData).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"未找到养成资料资源：{name}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return JsonConvert.DeserializeObject<T>(reader.ReadToEnd()) ?? throw new InvalidDataException($"养成资料为空：{name}");
    }

    /// <summary>匹配天赋书名称中的系列。</summary>
    [GeneratedRegex("^「(.+)」的(?:教导|指引|哲学)$")]
    private static partial Regex TalentRegex();

    /// <summary>匹配获得方式中的首领名称，例如“【30级以上】嵌合海盘兽掉落”；新的周本材料只写秘境名称，例如“【万有涅槃缚境】追忆：……”。</summary>
    [GeneratedRegex(@"^【(?:\d+级以上】(?<name>.+?)(?:挑战奖励|掉落)|(?<name>.+?)】追忆)")]
    private static partial Regex SourceRegex();
}
