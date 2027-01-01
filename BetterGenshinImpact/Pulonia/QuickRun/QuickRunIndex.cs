using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>
/// 不可变的条目索引：把养成资料、秘境、首领、路线和脚本整理成可以搜索和运行的条目。全部在内存中，不读写文件。
/// 所有列表都是后出现的内容在前：角色按首次祈愿日期，其余按上线先后，脚本按更新时间。
/// </summary>
public sealed class QuickRunIndex
{
    /// <summary>路线资源中各分类的目录名。</summary>
    private const string SpecialtyDirectory = "地方特产", MonsterDirectory = "敌人与魔物", MineralDirectory = "矿物", FoodDirectory = "食材与炼金";

    /// <summary>不分地区的分组名称。</summary>
    private const string EliteGroup = "精英怪物", CommonGroup = "普通怪物", MineralGroup = "矿物", FoodGroup = "食材与炼金";

    /// <summary>浏览时各分组的先后：地区后开放的在前，其余按习惯顺序；没有写在这里的归到最后的“其他”。</summary>
    private static readonly string[] GroupOrder =
        [.. CultivationData.Regions, EliteGroup, CommonGroup, MineralGroup, FoodGroup, "单手剑", "双手剑", "长柄武器", "弓", "法器"];

    /// <summary>各种资料都没有写明地区的首领、周本和特产，以来源或材料名称索引；人工维护。</summary>
    private static readonly Dictionary<string, string> SupplementaryRegions = new(StringComparer.Ordinal)
    {
        ["北风狼"] = "蒙德", ["无相之风"] = "蒙德", ["无相之冰"] = "蒙德", ["黄金王兽"] = "稻妻", ["深海龙蜥之群"] = "稻妻",
        ["冰风组曲"] = "枫丹", ["永恒超验统辖矩阵"] = "至冬",
        // 观测枢的词条没有地区标签，正文写明是至冬野外采集
        ["析晶褶伞"] = "至冬", ["妖精绿艾"] = "至冬"
    };

    /// <summary>建立索引的数据。</summary>
    private readonly QuickRunIndexSource _source;

    /// <summary>全部条目，以唯一键索引。</summary>
    private readonly Dictionary<string, QuickRunItem> _items = new(StringComparer.Ordinal);

    /// <summary>按显示顺序排列的全部条目，后上线的在前。</summary>
    private readonly QuickRunItem[] _orderedItems;

    /// <summary>首领材料到条目的对应。</summary>
    private readonly Dictionary<string, QuickRunItem> _bossesByMaterial = new(StringComparer.Ordinal);

    /// <summary>条目唯一键到需要它的角色名称。</summary>
    private readonly Dictionary<string, List<string>> _users = new(StringComparer.Ordinal);

    /// <summary>角色名称及别名的规范化文字。</summary>
    private readonly List<(CultivationCharacter Character, string[] Names)> _characters = [];

    /// <summary>武器名称的规范化文字。</summary>
    private readonly List<(CultivationWeapon Weapon, string[] Names)> _weapons = [];

    /// <summary>条目的规范化文字：标题，以及来源和其他可搜索名称。</summary>
    private readonly List<(QuickRunItem Item, string[] Names, string[] Keywords)> _searchItems = [];

    /// <summary>养成资料。</summary>
    public CultivationData Cultivation => _source.Cultivation;

    /// <summary>本机是否有可用的脚本仓库；没有时路线和脚本都需要先同步。</summary>
    public bool HasRepository => _source.Routes.Count + _source.Scripts.Count > 0;

    /// <summary>整理全部条目。</summary>
    /// <param name="source">索引数据。</param>
    public QuickRunIndex(QuickRunIndexSource source)
    {
        _source = source;
        // 1. 各类条目；排序是稳定的，没有收录上线先后的条目保持加入的顺序排在最后
        AddDomains();
        AddBosses();
        AddRoutes();
        AddWeeklyMaterials();
        AddLeyLines();
        AddScriptsAndSoloTasks();
        _orderedItems = _items.Values.OrderByDescending(item => item.Order).ToArray();

        // 2. 角色按首次祈愿的日期排列，还没有日期的是程序发布后的新角色；同时反查“哪些角色需要它”
        foreach (var character in Cultivation.Characters.Values.OrderByDescending(item => item.ReleaseDate ?? DateOnly.MaxValue)
                     .ThenByDescending(item => item.Rarity).ThenByDescending(item => item.Order))
        {
            var materials = GetMaterials(character);
            // 经验书和摩拉每个角色都需要，不必列出
            foreach (var item in materials.Talents.Concat(materials.Ascension).Where(item => item.Kind != QuickRunItemKind.LeyLine))
            {
                if (!_users.TryGetValue(item.Key, out var users)) _users[item.Key] = users = [];
                users.Add(character.Name);
            }

            _characters.Add((character, [Normalize(character.Name),
                .. _source.CharacterAliases.GetValueOrDefault(character.Name, []).Select(Normalize)]));
        }

        // 3. 搜索用的规范化文字只计算一次
        _weapons.AddRange(Cultivation.Weapons.Values.OrderByDescending(item => item.Order)
            .Select(item => (item, new[] { Normalize(item.Name) })));
        _searchItems.AddRange(_orderedItems.Select(item => (item, new[] { Normalize(item.Name) },
            item.Keywords.Append(item.Source).Select(Normalize).Where(text => text.Length > 0).ToArray())));
    }

    /// <summary>按唯一键查找条目。</summary>
    /// <param name="key">条目唯一键。</param>
    /// <returns>条目；仓库或资料中已经没有时为 null。</returns>
    public QuickRunItem? Find(string key) => _items.GetValueOrDefault(key);

    /// <summary>从临时计划的节点 ID 找回条目。</summary>
    /// <param name="taskId">节点 ID。</param>
    /// <returns>条目；已经不在索引中时为 null。</returns>
    public QuickRunItem? FindByTaskId(string taskId) => _items.Values.FirstOrDefault(item => QuickRunPlanBuilder.GetTaskId(item) == taskId);

    /// <summary>需要该条目的角色。</summary>
    /// <param name="item">条目。</param>
    /// <returns>角色名称，后上线的在前。</returns>
    public IReadOnlyList<string> GetUsers(QuickRunItem item) => _users.GetValueOrDefault(item.Key, []);

    /// <summary>角色页的素材。</summary>
    /// <param name="character">角色。</param>
    /// <returns>分组后的条目。</returns>
    public QuickRunCharacterMaterials GetMaterials(CultivationCharacter character)
    {
        var talents = new List<QuickRunItem>();
        if (character.TalentSeries is { } series && Find("talent:" + series) is { } talent) talents.Add(talent);
        talents.AddRange(character.MonsterSeries.Select(FindMonster).OfType<QuickRunItem>());
        if (character.WeeklyMaterial is { } weekly && Find("weekly:" + weekly) is { } weeklyItem) talents.Add(weeklyItem);

        var ascension = new List<QuickRunItem>();
        if (character.Specialty is { } specialty && Find("specialty:" + specialty) is { } specialtyItem) ascension.Add(specialtyItem);
        if (character.BossMaterial is { } material && _bossesByMaterial.TryGetValue(material, out var boss)) ascension.Add(boss);
        ascension.AddRange(_items.Values.Where(item => item.Kind == QuickRunItemKind.LeyLine));
        return new QuickRunCharacterMaterials(character, talents, ascension);
    }

    /// <summary>搜到角色时直接带出的最常用条目：天赋书、特产和首领。</summary>
    /// <param name="character">角色。</param>
    /// <returns>条目。</returns>
    public IReadOnlyList<QuickRunItem> GetHighlights(CultivationCharacter character)
    {
        var materials = GetMaterials(character);
        return [.. materials.Talents.Where(item => item.Kind == QuickRunItemKind.Talent),
            .. materials.Ascension.Where(item => item.Kind != QuickRunItemKind.LeyLine)];
    }

    /// <summary>武器的突破材料：秘境材料和怪物掉落。</summary>
    /// <param name="weapon">武器。</param>
    /// <returns>条目。</returns>
    public IReadOnlyList<QuickRunItem> GetMaterials(CultivationWeapon weapon)
        => [.. new[] { Find("weapon:" + weapon.DomainSeries) }.Concat(weapon.MonsterSeries.Select(FindMonster)).OfType<QuickRunItem>()];

    /// <summary>角色能用的武器，后上线的在前。</summary>
    /// <param name="character">角色。</param>
    /// <returns>武器。</returns>
    public IReadOnlyList<CultivationWeapon> GetWeapons(CultivationCharacter character)
        => _weapons.Select(item => item.Weapon).Where(item => item.WeaponType == character.WeaponType).ToArray();

    /// <summary>秘境在指定时间实际开放的一组；周日全部开放时为 null。</summary>
    /// <param name="group">任意一组。</param>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>同一秘境中开放的一组。</returns>
    public DomainDropGroup? FindOpenGroup(DomainDropGroup group, DateTimeOffset serverTime)
        => DomainDropGroup.GetOpenGroup(serverTime) is { } open
            ? _source.DropGroups.FirstOrDefault(item => item.DomainName == group.DomainName && item.Group == open) : null;

    /// <summary>
    /// 按分类列出全部内容，用于不知道名字时浏览。角色和素材按地区分组，武器按类型分组；组内后上线的在前。
    /// </summary>
    /// <param name="category">分类；常用由界面按用户的记录列出，这里没有内容。</param>
    /// <returns>该分类的全部分组，没有内容时为空。</returns>
    public IReadOnlyList<QuickRunGroup> Browse(QuickRunCategory category) => category switch
    {
        QuickRunCategory.Characters => GroupResults(_characters.Select(item => (item.Character.Region, new QuickRunSearchResult(Character: item.Character)))),
        QuickRunCategory.Weapons => GroupResults(_weapons.Select(item => (item.Weapon.WeaponType, new QuickRunSearchResult(Weapon: item.Weapon)))),
        QuickRunCategory.TalentDomains => BrowseItems(QuickRunItemKind.Talent),
        QuickRunCategory.WeaponDomains => BrowseItems(QuickRunItemKind.WeaponMaterial),
        QuickRunCategory.Artifacts => BrowseItems(QuickRunItemKind.Artifact),
        QuickRunCategory.WeeklyBosses => BrowseItems(QuickRunItemKind.WeeklyBoss),
        QuickRunCategory.Bosses => BrowseItems(QuickRunItemKind.Boss),
        QuickRunCategory.Monsters => BrowseItems(QuickRunItemKind.Monster),
        QuickRunCategory.Specialties => BrowseItems(QuickRunItemKind.Specialty),
        QuickRunCategory.MineralsAndFood => BrowseItems(QuickRunItemKind.Mineral, QuickRunItemKind.Food),
        QuickRunCategory.Scripts => BrowseItems(QuickRunItemKind.Script),
        _ => []
    };

    /// <summary>
    /// 搜索角色、武器和条目。依次为完全匹配、开头匹配、包含匹配；名称匹配先于来源等其他文字，
    /// 同级时用过的在前，再按角色、武器、条目种类排列，同一种类后上线的在前。
    /// </summary>
    /// <param name="text">搜索文字，忽略大小写、空格和标点。</param>
    /// <param name="isUsed">条目是否固定或最近用过。</param>
    /// <param name="limit">最多返回的条数。</param>
    /// <returns>搜索结果。</returns>
    public IReadOnlyList<QuickRunSearchResult> Search(string text, Func<string, bool> isUsed, int limit = 60)
    {
        var query = Normalize(text);
        if (query.Length == 0) return [];
        var results = new List<(int Rank, int Used, int Order, QuickRunSearchResult Result)>();
        foreach (var (character, names) in _characters)
            if (Match(names, query) is { } rank)
                results.Add((rank, 1, 0, new QuickRunSearchResult(Character: character)));
        foreach (var (weapon, names) in _weapons)
            if (Match(names, query) is { } rank)
                results.Add((rank, 1, 1, new QuickRunSearchResult(Weapon: weapon)));
        foreach (var (item, names, keywords) in _searchItems)
            if ((Match(names, query) ?? Match(keywords, query) + 3) is { } rank)
                results.Add((rank, isUsed(item.Key) ? 0 : 1, 2 + (int)item.Kind, new QuickRunSearchResult(Item: item)));
        // OrderBy 是稳定排序，同级保持原有顺序
        return results.OrderBy(item => item.Rank).ThenBy(item => item.Used).ThenBy(item => item.Order)
            .Select(item => item.Result).Take(limit).ToArray();
    }

    /// <summary>去掉空格和标点并转为小写，使“雾切”“「渔获」”“守望者堕天”都能匹配。</summary>
    internal static string Normalize(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>多个名称中最好的匹配程度：0 完全，1 开头，2 包含；都不匹配时为 null。</summary>
    private static int? Match(string[] names, string query)
    {
        int? best = null;
        foreach (var name in names)
        {
            var index = name.IndexOf(query, StringComparison.Ordinal);
            if (index < 0) continue;
            var rank = index > 0 ? 2 : name.Length == query.Length ? 0 : 1;
            if (best is null || rank < best) best = rank;
        }

        return best;
    }

    /// <summary>列出指定种类的条目。</summary>
    private QuickRunGroup[] BrowseItems(params QuickRunItemKind[] kinds)
        => GroupResults(_orderedItems.Where(item => kinds.Contains(item.Kind)).Select(item => (item.Group, new QuickRunSearchResult(Item: item))));

    /// <summary>按组名分组，组内保持原来的顺序；全部没有组名时只有一组，不需要标题。</summary>
    /// <param name="results">组名与内容。</param>
    private static QuickRunGroup[] GroupResults(IEnumerable<(string Group, QuickRunSearchResult Result)> results)
    {
        var groups = results.GroupBy(item => Array.IndexOf(GroupOrder, item.Group), item => item.Result)
            .OrderBy(group => group.Key < 0 ? int.MaxValue : group.Key).ToArray();
        return groups.Select(group => new QuickRunGroup(group.Key >= 0 ? GroupOrder[group.Key] : groups.Length > 1 ? "其他" : "", group.ToArray())).ToArray();
    }

    /// <summary>秘境、首领或材料所在的地区；依次查找名称，都没有收录时为空字符串。</summary>
    /// <param name="names">名称，例如周本材料和它的来源。</param>
    private string FindRegion(params string?[] names)
        => names.OfType<string>().Select(name => _source.Regions.GetValueOrDefault(name) ?? SupplementaryRegions.GetValueOrDefault(name)
            ?? Cultivation.GetRegion(name)).FirstOrDefault(region => region.Length > 0) ?? "";

    /// <summary>按怪物掉落系列查找条目。</summary>
    private QuickRunItem? FindMonster(string series) => Find("monster:" + series);

    /// <summary>加入条目；同名条目只保留第一个。</summary>
    private void Add(QuickRunItem item) => _items.TryAdd(item.Key, item);

    /// <summary>天赋书、武器材料和圣遗物，都由自动秘境执行。</summary>
    private void AddDomains()
    {
        // 同一秘境的三组先后相同，排在一起；图标用最高一档的材料
        var orders = _source.DropGroups.GroupBy(item => item.DomainName, StringComparer.Ordinal)
            .ToDictionary(item => item.Key, item => Cultivation.GetOrder(item.SelectMany(group => group.Items)), StringComparer.Ordinal);
        foreach (var group in _source.DropGroups.Where(item => item.DomainType == RewardDomainType.TalentMaterial))
        {
            // 材料名称形如“「公平」的哲学”，系列名取引号内的文字
            var series = group.Items[0].Split('「', '」')[1];
            Add(new QuickRunItem
            {
                Kind = QuickRunItemKind.Talent, Key = "talent:" + series, Name = $"「{series}」天赋书", Title = $"「{series}」",
                Source = group.DomainName, Keywords = group.Items, Target = group.DomainName, DropGroup = group,
                Icon = Cultivation.FindIcon(group.Items.Reverse()), Rarity = Cultivation.FindRarity(group.Items.Reverse()),
                Order = orders[group.DomainName], Group = FindRegion(group.DomainName)
            });
        }

        foreach (var group in _source.DropGroups.Where(item => item.DomainType == RewardDomainType.WeaponMaterial))
        {
            var series = CultivationData.GetSeriesName(group.Items);
            Add(new QuickRunItem
            {
                Kind = QuickRunItemKind.WeaponMaterial, Key = "weapon:" + series, Name = series,
                Source = group.DomainName, Keywords = group.Items, Target = group.DomainName, DropGroup = group,
                Icon = Cultivation.FindIcon(group.Items.Reverse()), Rarity = Cultivation.FindRarity(group.Items.Reverse()),
                Order = orders[group.DomainName], Group = FindRegion(group.DomainName)
            });
        }

        // 圣遗物每个套装一个条目，同一秘境的两套先后相同；还没有收录套装的新秘境用秘境名称
        foreach (var (domain, sets) in _source.ArtifactDomains)
            foreach (var name in sets.Count > 0 ? sets : [domain])
                Add(new QuickRunItem
                {
                    Kind = QuickRunItemKind.Artifact, Key = QuickRunItem.GetArtifactKey(name), Name = name, Source = domain, Target = domain,
                    Icon = Cultivation.FindIcon([name]), Rarity = Cultivation.FindRarity([name]), Order = Cultivation.GetOrder(sets),
                    Group = FindRegion(domain)
                });
    }

    /// <summary>首领：自动首领讨伐支持的，以及养成资料里用到但还不支持的。</summary>
    private void AddBosses()
    {
        var materialsByBoss = Cultivation.Characters.Values.Select(item => item.BossMaterial).OfType<string>().Distinct(StringComparer.Ordinal)
            .Where(Cultivation.MaterialSources.ContainsKey).ToLookup(material => Cultivation.MaterialSources[material], StringComparer.Ordinal);
        foreach (var boss in _source.SupportedBosses.Concat(materialsByBoss.Select(item => item.Key)).Distinct(StringComparer.Ordinal).ToArray())
        {
            var profile = TargetItemCatalog.Instance.TryGetBossProfile(boss, out var found) ? found : null;
            var materials = materialsByBoss[boss].Concat(profile is null ? [] : [profile.BossMaterial]).Distinct(StringComparer.Ordinal).ToArray();
            var item = new QuickRunItem
            {
                Kind = QuickRunItemKind.Boss, Key = "boss:" + boss, Name = boss, Title = materials.FirstOrDefault() ?? boss, Target = boss,
                Source = materials.Length > 0 ? "掉落 " + string.Join("、", materials) : "首领",
                Keywords = profile is null ? materials : [.. materials, .. profile.GemFamilies.Select(gem => gem.Name)],
                Icon = Cultivation.FindIcon(materials.Append(boss)), Rarity = Cultivation.FindRarity(materials.Append(boss)),
                Order = Cultivation.GetOrder(materials), Group = FindRegion(boss),
                IsSupported = _source.SupportedBosses.Contains(boss)
            };
            Add(item);
            foreach (var material in materials) _bossesByMaterial.TryAdd(material, item);
        }
    }

    /// <summary>特产、怪物掉落、矿物和食材的采集路线。</summary>
    private void AddRoutes()
    {
        // 1. 把路线文件按“分类/名称”归到材料或怪物，再分成方案；特产多一层国家目录
        var routes = _source.Routes.Where(item => !item.IsDirectory && item.Resource is not null)
            .Select(item => (Descriptor: item, Parts: item.Resource!.RelativePath.Split('/'))).ToArray();
        var specialties = Group(SpecialtyDirectory, 3);
        var monsters = Group(MonsterDirectory, 2);

        // 2. 特产：仓库里有路线的，以及养成资料里用到但没有路线的
        var countries = specialties.ToDictionary(item => item.Key, item => item.Value.Country, StringComparer.Ordinal);
        foreach (var name in specialties.Keys.Concat(Cultivation.Characters.Values.Select(item => item.Specialty).OfType<string>()).Distinct(StringComparer.Ordinal))
            AddRoute(QuickRunItemKind.Specialty, "specialty:" + name, name, countries.GetValueOrDefault(name) ?? "地方特产",
                FindRegion(name) is { Length: > 0 } region ? region : countries.GetValueOrDefault(name) ?? "",
                specialties.TryGetValue(name, out var found) ? found.Options : []);

        // 3. 怪物掉落：按人工对照表把掉落系列对应到怪物目录；没有收进对照表的怪物按目录名单独列出
        foreach (var series in Cultivation.MonsterSeries.Values)
            AddRoute(QuickRunItemKind.Monster, "monster:" + series.Series, string.Join("、", series.Items),
                string.Join("、", series.Directories), series.Items.Any(Cultivation.IsEliteDrop) ? EliteGroup : CommonGroup,
                [.. series.Directories.SelectMany(directory => monsters.TryGetValue(directory, out var found) ? found.Options : [])]);
        var mapped = Cultivation.MonsterSeries.Values.SelectMany(item => item.Directories).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, found) in monsters.Where(item => !mapped.Contains(item.Key)))
            AddRoute(QuickRunItemKind.Monster, "enemy:" + name, name, "怪物", "", found.Options);

        // 4. 矿物、食材与炼金材料
        foreach (var (name, found) in Group(MineralDirectory, 2))
            AddRoute(QuickRunItemKind.Mineral, "mineral:" + name, name, "矿物", MineralGroup, found.Options);
        foreach (var (name, found) in Group(FoodDirectory, 2))
            AddRoute(QuickRunItemKind.Food, "food:" + name, name, "食材与炼金", FoodGroup, found.Options);
        return;

        void AddRoute(QuickRunItemKind kind, string key, string name, string source, string group, IReadOnlyList<QuickRunRouteOption> options)
        {
            // 怪物掉落的名称是从低到高的几种材料，卡片标题和图标用最高一档
            var names = name.Split('、').Reverse().ToArray();
            Add(new QuickRunItem
            {
                Kind = kind, Key = key, Name = name, Title = names[0], Source = source, Routes = options, Group = group,
                Icon = Cultivation.FindIcon(names), Rarity = Cultivation.FindRarity(names), Order = Cultivation.GetOrder(names)
            });
        }

        // depth 为条目目录的层数（不含 pathing），例如“地方特产/枫丹/幽光星星”是 3
        Dictionary<string, (string Country, IReadOnlyList<QuickRunRouteOption> Options)> Group(string category, int depth) => routes
            .Where(item => item.Parts.Length > depth + 1 && item.Parts[1] == category)
            .GroupBy(item => item.Parts[depth], StringComparer.Ordinal)
            .ToDictionary(item => item.Key, item => (item.First().Parts[2], BuildOptions(item, depth)), StringComparer.Ordinal);
    }

    /// <summary>
    /// 把一个材料目录分成方案：直接放在材料目录里的路线是一套，每个子目录（含更深的目录）各是一套。
    /// </summary>
    private static IReadOnlyList<QuickRunRouteOption> BuildOptions(
        IEnumerable<(PuloniaTaskResourceDescriptor Descriptor, string[] Parts)> routes, int depth)
        => routes.GroupBy(item => (item.Descriptor.Resource!.RepositoryId,
                IsDirect: item.Parts.Length == depth + 2,
                Path: string.Join('/', item.Parts.Take(item.Parts.Length == depth + 2 ? depth + 1 : depth + 2))))
            .Select(group => new QuickRunRouteOption(group.Key.Path[(group.Key.Path.LastIndexOf('/') + 1)..],
                group.First().Descriptor.Resource!.WithPath(group.Key.Path), !group.Key.IsDirect,
                group.Select(item => new QuickRunRoute(item.Descriptor.DisplayName, item.Descriptor.Resource!,
                        QuickRunRouteOption.ReadCount(item.Descriptor.DisplayName), QuickRunNeedsExtensions.FromTags(item.Descriptor.Tags)))
                    .OrderBy(item => item.Resource.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();

    /// <summary>周本材料：只说明来源。</summary>
    private void AddWeeklyMaterials()
    {
        foreach (var material in Cultivation.Characters.Values.Select(item => item.WeeklyMaterial).OfType<string>().Distinct(StringComparer.Ordinal))
            Add(new QuickRunItem
            {
                Kind = QuickRunItemKind.WeeklyBoss, Key = "weekly:" + material, Name = material,
                Source = Cultivation.MaterialSources.TryGetValue(material, out var boss) ? boss : "周本", IsSupported = false,
                Icon = Cultivation.FindIcon([material]), Rarity = Cultivation.FindRarity([material]), Order = Cultivation.GetOrder([material]),
                Group = FindRegion(material, boss)
            });
    }

    /// <summary>地脉花：启示之花给经验书，藏金之花给摩拉。</summary>
    private void AddLeyLines()
    {
        foreach (var (material, type, keywords) in new[] { ("大英雄的经验", "启示之花", new[] { "地脉花", "经验书" }), ("摩拉", "藏金之花", ["地脉花"]) })
            Add(new QuickRunItem
            {
                Kind = QuickRunItemKind.LeyLine, Key = "leyline:" + type, Name = material, Source = type, Target = type,
                Keywords = keywords, Icon = Cultivation.FindIcon([material]), Rarity = Cultivation.FindRarity([material])
            });
    }

    /// <summary>脚本和独立任务。</summary>
    private void AddScriptsAndSoloTasks()
    {
        // 脚本没有上线先后，最近更新的在前
        foreach (var script in _source.Scripts.Where(item => item.Resource is not null).OrderByDescending(item => item.LastWriteTime))
        {
            // 仓库索引把脚本名称和说明写在一起，用“~|~”分隔
            var parts = script.Description.Split("~|~", 2);
            var name = parts.Length == 2 && parts[0].Trim().Length > 0 ? parts[0].Trim() : script.DisplayName;
            Add(new QuickRunItem
            {
                Kind = QuickRunItemKind.Script, Key = "js:" + script.Resource!.ScopeKey, Name = name,
                Source = parts[^1].Split('\n')[0].Trim() is { Length: > 0 } description ? description : "脚本",
                Keywords = [script.DisplayName, .. script.Tags], Script = script
            });
        }

        foreach (var task in _source.SoloTasks)
            Add(new QuickRunItem
            {
                Kind = QuickRunItemKind.SoloTask, Key = "solo:" + task.TaskType, Name = task.DisplayName,
                Source = "独立任务", Target = task.TaskType
            });
    }
}
