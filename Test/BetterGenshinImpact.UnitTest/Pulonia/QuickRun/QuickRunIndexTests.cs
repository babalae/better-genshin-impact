using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>快速运行的条目整理、搜索、状态、取队伍和临时计划。</summary>
public sealed class QuickRunIndexTests
{
    /// <summary>条目索引。</summary>
    private static readonly QuickRunIndex Index = QuickRunTestData.CreateIndex();

    /// <summary>2026-12-17 是周四，服务器时间中午。</summary>
    private static readonly DateTimeOffset Thursday = new(2026, 12, 17, 12, 0, 0, TimeSpan.FromHours(8));

    /// <summary>从角色能找到天赋书、怪物掉落、周本材料、特产和首领；从条目能反查角色。</summary>
    [Fact]
    public void Character_ListsMaterials()
    {
        var neuvillette = Index.Cultivation.Characters["那维莱特"];
        var materials = Index.GetMaterials(neuvillette);
        Assert.Equal(["talent:公平", "monster:异海"], materials.Talents.Take(2).Select(item => item.Key));
        Assert.Equal(QuickRunItemKind.WeeklyBoss, materials.Talents[^1].Kind);
        Assert.Equal(["specialty:幽光星星", "boss:千年珍珠骏麟", "leyline:启示之花", "leyline:藏金之花"], materials.Ascension.Select(item => item.Key));
        // 经验书和摩拉每个角色都需要，不反查，也不在搜索角色时带出
        Assert.Empty(Index.GetUsers(Index.Find("leyline:藏金之花")!));
        Assert.DoesNotContain(Index.GetHighlights(neuvillette), item => item.Kind == QuickRunItemKind.LeyLine);
        Assert.Contains("那维莱特", Index.GetUsers(Index.Find("specialty:幽光星星")!));
        Assert.All(Index.GetWeapons(neuvillette), weapon => Assert.Equal("法器", weapon.WeaponType));

        // 自动首领讨伐还不支持的首领仍然列出，说明来源
        var jean = Index.GetMaterials(Index.Cultivation.Characters["琴"]).Ascension.Single(item => item.Kind == QuickRunItemKind.Boss);
        Assert.Equal(("boss:无相之风", false), (jean.Key, jean.IsSupported));
    }

    /// <summary>武器的材料：秘境材料和两种怪物掉落。</summary>
    [Fact]
    public void Weapon_ListsMaterials()
    {
        var items = Index.GetMaterials(Index.Cultivation.Weapons["雾切之回光"]);
        Assert.Equal(["weapon:远海夷地", "monster:机关", "monster:刀镡"], items.Select(item => item.Key));
        Assert.NotNull(items[0].DropGroup);
    }

    /// <summary>角色别名、武器名、套装名、材料名、秘境名、首领名、怪物名和脚本名都能搜到；忽略标点。</summary>
    [Theory]
    [InlineData("水龙", "那维莱特")]
    [InlineData("雾切", "雾切之回光")]
    [InlineData("渔获", "「渔获」")]
    [InlineData("饰金之梦", "artifact:饰金之梦")]
    [InlineData("摩拉", "leyline:藏金之花")]
    [InlineData("公平的哲学", "talent:公平")]
    [InlineData("异色结晶石", "monster:异海")]
    [InlineData("千年珍珠骏麟", "boss:千年珍珠骏麟")]
    [InlineData("原海麟角", "boss:千年珍珠骏麟")]
    [InlineData("飞萤", "enemy:飞萤")]
    [InlineData("水晶块", "mineral:水晶块")]
    [InlineData("自动钓鱼助手", "js:official/js/AutoFish")]
    [InlineData("autofish", "js:official/js/AutoFish")]
    public void Search_FindsFirst(string text, string expected) => Assert.Equal(expected, Describe(Index.Search(text, _ => false)[0]));

    /// <summary>完全匹配先于包含匹配，同级时用过的在前；没有匹配时为空。</summary>
    [Fact]
    public void Search_OrdersByMatchAndUsage()
    {
        Assert.Equal(["solo:solo.auto_fishing", "js:official/js/AutoFish"], Index.Search("自动钓鱼", _ => false).Select(Describe));
        Assert.Equal("js:official/js/AutoFish", Describe(Index.Search("自动", key => key.StartsWith("js:"))[0]));
        Assert.Empty(Index.Search("不存在的东西", _ => false));
        Assert.Empty(Index.Search(" 「」", _ => false));
    }

    /// <summary>分组按固定顺序，组内后出现的在前：角色按首次祈愿日期，秘境、特产和武器按上线先后，脚本按更新时间。</summary>
    [Fact]
    public void Browse_OrdersNewestFirst()
    {
        var characters = Index.Browse(QuickRunCategory.Characters);
        AssertBefore(characters.Select(group => group.Name), "至冬", "纳塔", "枫丹", "须弥", "稻妻", "璃月", "蒙德");
        Assert.All(characters, group => Assert.Equal(group.Results.Select(item => item.Character!.ReleaseDate).OrderDescending(),
            group.Results.Select(item => item.Character!.ReleaseDate)));
        AssertBefore(characters.SelectMany(group => group.Results).Select(item => item.Character!.Name), "芙宁娜", "夏洛蒂", "可莉", "温迪", "琴");
        AssertBefore(Index.GetUsers(Index.Find("specialty:琉璃袋")!), "白术", "七七");

        var weapons = Index.Browse(QuickRunCategory.Weapons);
        Assert.Equal(["单手剑", "双手剑", "长柄武器", "弓", "法器"], weapons.Select(group => group.Name));
        Assert.All(weapons, group => Assert.Equal(group.Results.Select(item => item.Weapon!.Order).OrderDescending(), group.Results.Select(item => item.Weapon!.Order)));
        AssertBefore(Index.GetWeapons(Index.Cultivation.Characters["那维莱特"]).Select(item => item.Name), "万世流涌大典", "神乐之真意", "天空之卷");

        // 同一国家的秘境排在一起，同一秘境的三组保持开放顺序；1.0 版本的璃月晚于蒙德
        AssertBefore(Keys(QuickRunCategory.TalentDomains), "talent:慈爱", "talent:月光", "talent:公平", "talent:正义", "talent:秩序", "talent:诤言",
            "talent:浮世", "talent:繁荣", "talent:自由");
        AssertBefore(Keys(QuickRunCategory.WeaponDomains), "weapon:苍星军势", "weapon:悠古弦音", "weapon:远海夷地", "weapon:漆黑陨铁");
        AssertBefore(Keys(QuickRunCategory.Specialties), "specialty:植绒草", "specialty:幽光星星", "specialty:琉璃袋", "specialty:风车菊");
        AssertBefore(Keys(QuickRunCategory.Bosses), "boss:千年珍珠骏麟", "boss:急冻树");
        AssertBefore(Keys(QuickRunCategory.Monsters), "monster:幻造", "monster:异海", "monster:刀镡", "enemy:飞萤");
        Assert.Equal(["js:official/js/AutoFish", "js:official/js/NoDescription"], Keys(QuickRunCategory.Scripts));

        // 圣遗物每个套装一个条目；没有收录套装的新秘境用秘境名称，不知道地区时归到最后的“其他”。只有一组时没有组名
        Assert.Equal([("须弥", "artifact:深林的记忆"), ("须弥", "artifact:饰金之梦"), ("其他", "artifact:新秘境")],
            Index.Browse(QuickRunCategory.Artifacts).SelectMany(group => group.Results.Select(result => (group.Name, result.Item!.Key))));
        Assert.Equal("", Assert.Single(Index.Browse(QuickRunCategory.Scripts)).Name);
        return;

        static IEnumerable<string> Keys(QuickRunCategory category) => Index.Browse(category).SelectMany(group => group.Results).Select(result => result.Item!.Key);

        static void AssertBefore(IEnumerable<string> actual, params string[] expected) => Assert.Equal(expected, actual.Where(expected.Contains));
    }

    /// <summary>角色、武器和各类素材都有图标；脚本和仓库里单独列出的怪物没有，界面显示首字。</summary>
    [Fact]
    public void Items_HaveIcons()
    {
        Assert.All(new[]
        {
            "talent:公平", "weapon:悠古弦音", "artifact:饰金之梦", "boss:千年珍珠骏麟", "boss:无相之风", "leyline:启示之花", "leyline:藏金之花", "specialty:幽光星星", "monster:异海",
            "mineral:水晶块", "food:甜甜花", "weekly:北风之尾"
        }, key => Assert.NotNull(Index.Find(key)!.Icon));
        Assert.Equal(Index.Cultivation.FindIcon(["「公平」的哲学"]), Index.Find("talent:公平")!.Icon);
        Assert.Null(Index.Find("js:official/js/AutoFish")!.Icon);
    }

    /// <summary>方案：直接放在材料目录的路线是一套，每个子目录各是一套；数量取自文件名。</summary>
    [Fact]
    public void Routes_AreGroupedByAuthor()
    {
        var star = Index.Find("specialty:幽光星星")!;
        Assert.Equal("枫丹", star.Source);
        Assert.Equal(2, star.Routes.Count);
        var first = star.Routes.Single(option => option.Name == "幽光星星@甲");
        Assert.Equal((2, 20, "official/pathing/地方特产/枫丹/幽光星星/幽光星星@甲", true),
            (first.Routes.Count, first.Count, first.Key, first.IsRecursive));

        var bag = Index.Find("specialty:琉璃袋")!;
        var direct = bag.Routes.Single(option => !option.IsRecursive);
        Assert.Equal(("琉璃袋", 1, 3), (direct.Name, direct.Routes.Count, direct.Count));
        Assert.Null(bag.Routes.Single(option => option.Name == "效率版").Count);
    }

    /// <summary>文件名中的数量写法。</summary>
    [Theory]
    [InlineData("04-幽光星星-新枫丹科学院-15个", 15)]
    [InlineData("02-琉璃百合-璃月港左-7个+霓裳花4x2个", 7)]
    [InlineData("债务处理人-赤王陵左上（3）", 3)]
    [InlineData("01-孑遗的留迹x2", 2)]
    [InlineData("02-水晶块-天衡山西南(有战斗,精英200x1)-5个", 5)]
    [InlineData("04-风车菊-风起地3", null)]
    public void RouteName_ReadsCount(string name, int? expected) => Assert.Equal(expected, QuickRunRouteOption.ReadCount(name));

    /// <summary>默认方案：用户选过的优先；否则先看现有队伍能不能跑，再看数量。</summary>
    [Fact]
    public void RouteSelector_PrefersRunnableOption()
    {
        var star = Index.Find("specialty:幽光星星")!;
        var settings = new QuickRunTeamSettings();
        Assert.Equal("幽光星星@甲", QuickRunRouteSelector.Select(star, null, Resolver(settings))!.Name);
        Assert.Equal("有草神@乙", QuickRunRouteSelector.Select(star, star.Routes.Single(option => option.Name == "有草神@乙").Key, Resolver(settings))!.Name);
        // 指定过有纳西妲的队伍后，数量更多的方案成为默认
        settings.Characters[QuickRunNeeds.Nahida] = new QuickRunTeamChoice(QuickRunTeamMode.Current);
        Assert.Equal("有草神@乙", QuickRunRouteSelector.Select(star, null, Resolver(settings))!.Name);
        Assert.Null(QuickRunRouteSelector.Select(Index.Find("talent:公平")!, null, Resolver(settings)));
    }

    /// <summary>队伍要求取自路线正文的动作。</summary>
    [Fact]
    public void RouteNeeds_AreReadFromActions()
    {
        const string json = """{"positions":[{"action":"fight"},{"action":null},{"x":1},{"action":"nahida_collect"},{"action":"electro_collect"}]}""";
        Assert.Equal(QuickRunNeeds.Fight | QuickRunNeeds.Nahida | QuickRunNeeds.Electro, QuickRunRouteSelector.ReadNeeds(json));
        Assert.Equal("纳西妲、雷元素角色", QuickRunRouteSelector.ReadNeeds(json).DescribeCharacters());
        Assert.Equal(QuickRunNeeds.None, QuickRunRouteSelector.ReadNeeds("{}"));
    }

    /// <summary>取队伍的四层顺序，以及每一层缺少时的结果。</summary>
    [Fact]
    public void TeamResolver_FollowsOrder()
    {
        var own = new QuickRunTeamChoice(QuickRunTeamMode.Current);
        var collect = new QuickRunTeamChoice(QuickRunTeamMode.Condition);
        var nahida = new QuickRunTeamChoice(QuickRunTeamMode.Team, "cbt_nahida");
        var teams = PuloniaCombatTeamSettings.CreateInitial();
        teams.Teams.Add(new PuloniaCombatTeam { Id = "cbt_nahida", Name = "草神队" });

        // 1. 什么都没选：每个用途各自报告缺少
        var empty = Resolver(new QuickRunTeamSettings(), teams);
        Assert.Equal(QuickRunTeamGap.Combat, empty.ResolveCombat(false).Gap);
        Assert.Equal(QuickRunTeamGap.Combat, empty.ResolveRoute(null, QuickRunNeeds.Fight).Gap);
        Assert.Equal(QuickRunTeamGap.Collect, empty.ResolveRoute(null, QuickRunNeeds.None).Gap);
        var missing = empty.ResolveRoute(null, QuickRunNeeds.Nahida | QuickRunNeeds.Fight);
        Assert.Equal((QuickRunTeamGap.Characters, QuickRunNeeds.Nahida), (missing.Gap, missing.MissingCharacters));
        Assert.Equal(own, empty.ResolveRoute(own, QuickRunNeeds.Nahida).Choice);

        // 2. 全部选过：条目自己选的 → 特定角色 → 途中战斗 → 采集
        var settings = new QuickRunTeamSettings { IsCombatConfirmed = true, Collect = collect, Characters = { [QuickRunNeeds.Nahida] = nahida } };
        var resolver = Resolver(settings, teams);
        Assert.Equal(own, resolver.ResolveRoute(own, QuickRunNeeds.Nahida | QuickRunNeeds.Fight).Choice);
        Assert.Equal(nahida, resolver.ResolveRoute(null, QuickRunNeeds.Nahida | QuickRunNeeds.Fight).Choice);
        Assert.Equal(QuickRunTeamChoice.Default, resolver.ResolveRoute(null, QuickRunNeeds.Fight).Choice);
        Assert.Equal(collect, resolver.ResolveRoute(null, QuickRunNeeds.None).Choice);

        // 3. 同时需要两种角色：只有指定了同一支队伍才能直接使用
        Assert.Equal(QuickRunTeamGap.Characters, resolver.ResolveRoute(null, QuickRunNeeds.Nahida | QuickRunNeeds.Mining).Gap);
        settings.Characters[QuickRunNeeds.Mining] = own;
        Assert.Equal(QuickRunTeamGap.Characters, resolver.ResolveRoute(null, QuickRunNeeds.Nahida | QuickRunNeeds.Mining).Gap);
        settings.Characters[QuickRunNeeds.Mining] = nahida;
        Assert.Equal(nahida, resolver.ResolveRoute(null, QuickRunNeeds.Nahida | QuickRunNeeds.Mining).Choice);

        // 4. 队伍被删除后回到没选过；已有条件配置时采集默认沿用它；默认队伍填过队伍名时不再询问
        teams.Teams.RemoveAt(1);
        Assert.Equal(QuickRunTeamGap.Characters, resolver.ResolveRoute(null, QuickRunNeeds.Nahida).Gap);
        Assert.Equal(QuickRunTeamMode.Condition, new QuickRunTeamResolver(new QuickRunTeamSettings(), teams, true).ResolveRoute(null, QuickRunNeeds.None).Choice!.Mode);
        teams.DefaultTeam.Setup = teams.DefaultTeam.Setup with { PartyName = "主队" };
        Assert.Equal(QuickRunTeamGap.None, Resolver(new QuickRunTeamSettings(), teams).ResolveRoute(null, QuickRunNeeds.Fight).Gap);
    }

    /// <summary>秘境状态：开放日、不开放时的说明；首领不支持时不能运行。</summary>
    [Fact]
    public void Status_DescribesDomainsAndBosses()
    {
        Assert.Equal((QuickRunAvailability.Ready, "今天开放"), Status("talent:公平", Thursday));
        Assert.Equal((QuickRunAvailability.NeedsConfirm, "明天开放"), Status("talent:正义", Thursday));
        Assert.Equal((QuickRunAvailability.NeedsConfirm, "后天开放"), Status("talent:秩序", Thursday));
        Assert.Equal((QuickRunAvailability.Ready, "今天开放"), Status("talent:秩序", Thursday.AddDays(3)));
        Assert.Equal(QuickRunAvailability.Ready, Status("artifact:饰金之梦", Thursday).Availability);
        Assert.Equal(QuickRunAvailability.Unavailable, Status("boss:无相之风", Thursday).Availability);
        Assert.Equal(QuickRunAvailability.Open, Status("solo:solo.auto_fishing", Thursday).Availability);
        var context = new QuickRunStatusContext(Thursday, Thursday, 480, PuloniaRouteCompletionIndex.Empty);
        Assert.Contains("「公平」的哲学", QuickRunStatusEvaluator.Evaluate(Index.Find("talent:正义")!, null, false, Index, context).ConfirmText);
    }

    /// <summary>路线状态：扣掉没刷新的条数和数量，全部没刷新时说明何时刷新。</summary>
    [Fact]
    public void Status_CountsRefreshedRoutes()
    {
        var item = Index.Find("specialty:幽光星星")!;
        var option = item.Routes.Single(route => route.Name == "幽光星星@甲");
        Assert.Equal((QuickRunAvailability.Ready, "可跑 2 条，约 20 个"), Evaluate(0, false));
        Assert.Equal((QuickRunAvailability.Ready, "可跑 1/2 条，约 5 个"), Evaluate(1, false));
        var (availability, text) = Evaluate(2, false);
        Assert.Equal(QuickRunAvailability.NeedsConfirm, availability);
        Assert.EndsWith("起刷新", text);
        Assert.Equal((QuickRunAvailability.Ready, "可跑 2 条，约 20 个"), Evaluate(2, true));
        Assert.Equal(QuickRunAvailability.NeedsRepository,
            QuickRunStatusEvaluator.Evaluate(item, null, false, new QuickRunIndex(new QuickRunIndexSource()), Context(0)).Availability);

        (QuickRunAvailability, string) Evaluate(int completed, bool ignores)
        {
            var status = QuickRunStatusEvaluator.Evaluate(item, option, ignores, Index, Context(completed));
            return (status.Availability, status.Text);
        }

        QuickRunStatusContext Context(int completed) => new(Thursday, Thursday, 480, new PuloniaRouteCompletionIndex(option.Routes.Take(completed).Select(route =>
        {
            var rule = PuloniaRouteCooldown.Resolve(null, route.Resource, new JObject());
            return new PuloniaRouteCompletion
            {
                Route = rule.FileIdentity, CompletedAt = Thursday.AddHours(-1).ToUniversalTime(), RunId = "run_test", TaskAddress = "plan/task",
                Attempt = 1, Instance = PuloniaInstanceKey.Primary, Rule = PuloniaRouteCompletionRule.From(rule)
            };
        })));
    }

    /// <summary>临时计划：秘境自动填写奖励序号，路线写明队伍来源，跳过部分路线时展开；节点 ID 每次相同。</summary>
    [Fact]
    public void PlanBuilder_CreatesNodes()
    {
        var domain = QuickRunPlanBuilder.Build(Index.Find("talent:正义")!, new QuickRunEntry { Parameters = new JObject { ["reward_recognition_enabled"] = true } }, null);
        var task = Assert.Single(domain.RootTask.Children);
        Assert.Equal((PuloniaId.QuickRunPlanId, "solo.auto_domain", "苍白的遗荣", "2", true), (domain.Id, task.TaskType, (string?)task.Parameters["domain_name"],
            (string?)task.Parameters["sunday_selected_value"], (bool)task.Parameters["reward_recognition_enabled"]!));
        Assert.Equal(task.Id, QuickRunPlanBuilder.Build(Index.Find("talent:正义")!, new QuickRunEntry(), null).RootTask.Children[0].Id);

        task = QuickRunPlanBuilder.Build(Index.Find("leyline:藏金之花")!, new QuickRunEntry { Parameters = new JObject { ["country"] = "枫丹" } }, null).RootTask.Children[0];
        Assert.Equal(("solo.auto_ley_line_outcrop", "藏金之花", "枫丹"),
            (task.TaskType, (string?)task.Parameters["ley_line_outcrop_type"], (string?)task.Parameters["country"]));

        var star = Index.Find("specialty:幽光星星")!;
        var option = star.Routes.Single(route => route.Name == "幽光星星@甲");
        var directory = QuickRunPlanBuilder.Build(star, new QuickRunEntry(), new QuickRunRoutePlan(option, new QuickRunTeamChoice(QuickRunTeamMode.Team, "cbt_x"), true));
        task = directory.RootTask.Children[0];
        Assert.Equal((option.Key, true, "continue"), (task.Source!.Resource!.ScopeKey, task.Source.Recursive, task.Policy.FailureBehavior));
        Assert.Equal(("team", "cbt_x", "disabled"), ((string?)task.Settings["party.source"], (string?)task.Settings["party.team"], (string?)task.Settings["route.cooldown"]!["mode"]));

        var partial = QuickRunPlanBuilder.Build(star, new QuickRunEntry(), new QuickRunRoutePlan(option, new QuickRunTeamChoice(QuickRunTeamMode.Current), false, [option.Routes[1]]));
        task = partial.RootTask.Children[0];
        Assert.Null(task.Source);
        Assert.Equal("02-幽光星星-西-5个", Assert.Single(task.Children).Name);
        Assert.Equal(("fixed", ""), ((string?)task.Settings["party.source"], (string?)task.Settings["party.party_name"]));

        // 全部结果都能作为计划通过格式校验
        Assert.All([domain, directory, partial], plan => PuloniaTaskJson.ClonePlan(plan));
        Assert.Equal("原海异种", QuickRunPlanBuilder.GetRunName(Index.Find("monster:异海")!));
    }

    /// <summary>取得条目状态的两个主要字段。</summary>
    private static (QuickRunAvailability Availability, string Text) Status(string key, DateTimeOffset serverTime)
    {
        var status = QuickRunStatusEvaluator.Evaluate(Index.Find(key)!, null, false, Index,
            new QuickRunStatusContext(serverTime, serverTime, 480, PuloniaRouteCompletionIndex.Empty));
        return (status.Availability, status.Text);
    }

    /// <summary>建立取队伍的计算器。</summary>
    private static QuickRunTeamResolver Resolver(QuickRunTeamSettings settings, PuloniaCombatTeamSettings? teams = null)
        => new(settings, teams ?? PuloniaCombatTeamSettings.CreateInitial(), false);

    /// <summary>搜索结果的可比较写法：条目为唯一键，角色和武器为名称。</summary>
    private static string Describe(QuickRunSearchResult result) => result.Character?.Name ?? result.Weapon?.Name ?? result.Item!.Key;
}
