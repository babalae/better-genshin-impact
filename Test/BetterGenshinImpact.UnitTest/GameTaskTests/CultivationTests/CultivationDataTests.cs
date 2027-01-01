using System.Net.Http;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.UnitTest.GameTaskTests.ResinPlanTests;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.CultivationTests;

/// <summary>养成资料：内置内容、来源解析、联网更新，以及秘境材料的开放日。</summary>
public sealed class CultivationDataTests
{
    /// <summary>观测枢和养成计算器的响应，以地址的结尾索引：一个新角色、它用到的新首领材料和新周本材料，以及已经收录的旧角色。</summary>
    private static readonly Dictionary<string, string> WikiResponses = new()
    {
        ["channel_id=25"] = """
            {"retcode":0,"data":{"list":[{"list":[
              {"content_id":"999001","title":"新角色","icon":"https://example.com/new.png","ext":"{\"c_25\":{\"filter\":{\"text\":\"[\\\"星级/五星\\\",\\\"元素/水\\\",\\\"武器/法器\\\"]\"}}}"},
              {"content_id":"999002","title":"旅行者·水","icon":"https://example.com/traveler.png","ext":"{}"},
              {"content_id":"999003","title":"爱诺","icon":"https://example.com/aino.png","ext":""}
            ]}]}}
            """,
        ["channel_id=13"] = """
            {"retcode":0,"data":{"list":[{"list":[
              {"content_id":"999011","title":"新首领材料","icon":"","ext":"{\"c_13\":{\"filter\":{\"text\":\"[\\\"获取方式/首领敌人掉落\\\",\\\"道具类型/角色培养素材\\\"]\"}}}"},
              {"content_id":"999012","title":"新周本材料","icon":"","ext":"{\"c_13\":{\"filter\":{\"text\":\"[\\\"获取方式/征讨领域掉落\\\",\\\"道具类型/角色培养素材\\\"]\"}}}"},
              {"content_id":"999013","title":"任务道具","icon":"","ext":"{\"c_13\":{\"filter\":{\"text\":\"[\\\"道具类型/任务道具\\\"]\"}}}"}
            ]}]}}
            """,
        ["entry_page_id=999001"] = """
            {"retcode":0,"data":{"page":{"modules":[
              {"components":[{"component_id":"role_base_info","data":"{}"}]},
              {"components":[{"component_id":"role_ascension","data":"{\"list\":[{\"materials\":[{\"nickname\":\"涤净青金\"},{\"nickname\":\"新首领材料\"},{\"nickname\":\"幽光星星\"},{\"nickname\":\"异海凝珠\"},{\"nickname\":\"摩拉\"}]}]}"}]},
              {"components":[{"component_id":"role_talent","data":"{\"row\":[\"<span data-entry-name=\\\"「公平」的指引\\\"></span><span data-entry-name=\\\"新周本材料\\\"></span>\"]}"}]}
            ]}}}
            """,
        ["entry_page_id=999011"] = """
            {"retcode":0,"data":{"page":{"modules":[{"components":[{"component_id":"material_base_info","data":"{\"materials\":{\"value\":\"<p>【30级以上】</p><p>新首领</p><p>掉落</p>\"}}"}]}]}}}
            """,
        ["entry_page_id=999012"] = """
            {"retcode":0,"data":{"page":{"modules":[{"components":[{"component_id":"material_base_info","data":"{\"materials\":{\"value\":\"<p>【新秘境】追忆：示例Ⅱ/Ⅲ/Ⅳ</p>\"}}"}]}]}}}
            """,
        ["avatar/list"] = """
            {"retcode":0,"data":{"list":[
              {"id":10009999,"name":"新角色","icon":"https://example.com/calculator-new.png","element_attr_id":3,"max_level":90,
               "skill_list":[{"group_id":1,"max_level":10},{"group_id":2,"max_level":1}]},
              {"id":10000120,"name":"爱诺","icon":"https://example.com/calculator-aino.png","element_attr_id":3,"max_level":90,"skill_list":[]}
            ]}}
            """,
        ["batch_compute"] = """
            {"retcode":0,"data":{"overall_consume":[
              {"id":1,"name":"新首领材料","icon":"https://example.com/calculator-boss.png"},
              {"id":2,"name":"幽光星星","icon":"https://example.com/calculator-other.png"},
              {"id":3,"name":"没有收录","icon":"https://example.com/calculator-unknown.png"}
            ]}}
            """
    };

    /// <summary>抽查角色与武器的材料；没有养成资料的页面不收录，天赋与突破共用的怪物掉落只列一次。</summary>
    [Fact]
    public void BuiltIn_ContainsCharactersAndWeapons()
    {
        var data = CultivationData.BuiltIn;
        var aino = data.Characters["爱诺"];
        Assert.Equal((4, "水", "双手剑", "乐园", "丝织之羽", "便携轴承", "精密型月矩力冲鸭模具"),
            (aino.Rarity, aino.Element, aino.WeaponType, aino.TalentSeries, aino.WeeklyMaterial, aino.Specialty, aino.BossMaterial));
        Assert.Equal(["机轴"], aino.MonsterSeries);
        Assert.DoesNotContain("旅行者", data.Characters.Keys);
        Assert.Equal((new DateOnly(2025, 9, 10), true), (aino.ReleaseDate, aino.Icon?.StartsWith("https://", StringComparison.Ordinal)));
        Assert.True(data.Characters.Count >= 124);

        var mistsplitter = data.Weapons["雾切之回光"];
        Assert.Equal((5, "单手剑", "远海夷地"), (mistsplitter.Rarity, mistsplitter.WeaponType, mistsplitter.DomainSeries));
        Assert.Equal(["机关", "刀镡"], mistsplitter.MonsterSeries);
        Assert.True(data.Weapons.Count >= 255);
        Assert.All(data.Characters.Values, item => Assert.True(item is { Rarity: 4 or 5, Element.Length: 1, WeaponType.Length: > 0, TalentSeries: not null, ReleaseDate: not null, Icon: not null }, item.Name));
        Assert.All(data.Weapons.Values, item => Assert.True(item is { Rarity: > 0, WeaponType.Length: > 0, MonsterSeries.Count: 2 }, item.Name));
        // 角色、武器和它们的材料都已经有养成计算器的图标，运行时不需要再请求
        Assert.All(new[] { WikiSection.Characters, WikiSection.Weapons }, section => Assert.Empty(data.GetNamesWithoutIcon(section)));
        Assert.All(data.Characters.Values.SelectMany(item => new[] { item.Icon, data.FindIcon([item.Specialty!]), data.FindIcon([item.BossMaterial!]), data.FindIcon([item.WeeklyMaterial!]) })
            .Concat(data.Weapons.Values.Select(item => item.Icon)).Append(data.FindIcon(["摩拉"])).Append(data.FindIcon(["逐影猎人"])),
            icon => Assert.Contains("/e20200928calculate/", icon));

        Assert.Equal("北风狼", data.MaterialSources["北风之尾"]);
        Assert.Equal("实验性场力发生装置", data.MaterialSources["「图比昂装置」"]);
    }

    /// <summary>每个角色和武器用到的怪物掉落都在对照表中，每个天赋书和武器材料系列都能找到秘境。</summary>
    [Fact]
    public void BuiltIn_ReferencesAreComplete()
    {
        var data = CultivationData.BuiltIn;
        var series = data.Characters.Values.SelectMany(item => item.MonsterSeries).Concat(data.Weapons.Values.SelectMany(item => item.MonsterSeries));
        Assert.All(series, item => Assert.Contains(item, data.MonsterSeries.Keys));
        Assert.All(data.MonsterSeries.Values, item => Assert.Equal(3, item.Items.Count));

        var groups = TargetItemCatalog.Instance.DomainDropGroups;
        Assert.All(data.Characters.Values.Select(item => item.TalentSeries).OfType<string>(),
            item => Assert.Single(groups, group => group.Items.Contains($"「{item}」的哲学")));
        Assert.All(data.Weapons.Values.Select(item => item.DomainSeries),
            item => Assert.Single(groups, group => group.Items.All(name => name.StartsWith(item, StringComparison.Ordinal))));

        // 自动首领讨伐支持的首领，其材料来源与奖励数据一致
        foreach (var (material, boss) in data.MaterialSources)
            if (TargetItemCatalog.Instance.TryGetBossProfile(boss, out var profile))
                Assert.Equal(material, profile.BossMaterial);
        Assert.NotEmpty(AutoBossRouteCatalog.Entries);
    }

    /// <summary>48 组材料的开放日与 WIKI 一致：凌晨 4 点换日，周日全部开放。</summary>
    [Theory]
    [InlineData(1, "公平,慈爱,月光,浮世,繁荣,自由,角逐,诤言", "奇巧秘器,孤云寒林,悠古弦音,苍星军势,谧林涓露,贡祭炽心,远海夷地,高塔孤王")]
    [InlineData(2, "乐园,勤劳,坚忍,巧思,抗争,正义,焚燔,风雅", "凛风奔狼,纯圣露滴,绿洲花园,藏窖灵浆,谵妄圣主,长夜燧火,雾海云间,鸣神御灵")]
    [InlineData(3, "天光,浪迹,秩序,笃行,纷争,荣光,诗文,黄金", "今昔剧画,凛雪帝皇,无垢之海,漆黑陨铁,烈日威权,狮牙斗士,神合秘烟,终北遗嗣")]
    public void DropGroups_FollowOpeningDays(int group, string talents, string weapons)
    {
        var groups = TargetItemCatalog.Instance.DomainDropGroups;
        Assert.Equal(48, groups.Count);
        var matched = talents.Split(',').Select(series => Assert.Single(groups, item => item.Items.Contains($"「{series}」的哲学")))
            .Concat(weapons.Split(',').Select(series => Assert.Single(groups, item => item.Items[0].StartsWith(series, StringComparison.Ordinal))))
            .ToArray();
        Assert.Equal(16, matched.Distinct().Count());
        Assert.All(matched, item => Assert.Equal(group, item.Group));

        // 2026-12-14 是周一；凌晨 4 点之前仍算前一天（周日，全部开放）
        var monday = new DateTimeOffset(2026, 12, 14, 4, 0, 0, TimeSpan.FromHours(8));
        Assert.True(matched[0].IsOpen(monday.AddMinutes(-1)));
        Assert.Equal(new[] { 1, 2, 3, 1, 2, 3 }.Select(open => open == group).Append(true),
            Enumerable.Range(0, 7).Select(day => matched[0].IsOpen(monday.AddDays(day))));
        Assert.Equal(group - 1, matched[0].GetDaysUntilOpen(monday));
        // 周四开放第 1 组，第 2、3 组依次顺延；周六时离周日只差一天
        Assert.Equal(group - 1, matched[0].GetDaysUntilOpen(monday.AddDays(3)));
        Assert.Equal(group == 3 ? 0 : 1, matched[0].GetDaysUntilOpen(monday.AddDays(5)));
    }

    /// <summary>图标、上线先后和系列名：首领按别名前的名称查找，由多个名称组成时取最早的一个。</summary>
    [Fact]
    public void BuiltIn_FindsIconsAndOrder()
    {
        var data = CultivationData.BuiltIn;
        Assert.All(new[] { "逐影猎人", "「公平」的哲学", "幽光星星", "千年珍珠骏麟", "无相之雷", "纯水精灵", "水晶块" }, name => Assert.NotNull(data.FindIcon([name])));
        Assert.Null(data.FindIcon(["不存在"]));
        Assert.Equal(data.FindIcon(["幽光星星"]), data.FindIcon(["不存在", "幽光星星"]));
        Assert.True(data.GetOrder(["幽光星星"]) > data.GetOrder(["琉璃袋"]));
        Assert.Equal(data.GetOrder(["琉璃袋"]), data.GetOrder(["不存在", "幽光星星", "琉璃袋"]));
        Assert.Equal(0, data.GetOrder(["不存在"]));
        Assert.Equal((3, 4, 0), (data.FindRarity(["摩拉"]), data.FindRarity(["不存在", "大英雄的经验"]), data.FindRarity(["不存在"])));
        Assert.Equal(("枫丹", "枫丹", ""), (data.GetRegion("那维莱特"), data.GetRegion("幽光星星"), data.GetRegion("摩拉")));
        Assert.Equal("漆黑陨铁", CultivationData.GetSeriesName(["漆黑陨铁的一粒", "漆黑陨铁的一片", "漆黑陨铁的一角", "漆黑陨铁的一块"]));
        Assert.Equal("今昔剧画", CultivationData.GetSeriesName(["今昔剧画之恶尉", "今昔剧画之虎啮", "今昔剧画之一角", "今昔剧画之鬼人"]));
    }

    /// <summary>联网结果补充新角色和新材料，排在最前，图标取自养成计算器；已有角色的图标、材料和日期保留。</summary>
    [Fact]
    public async Task Catalog_UpdatesFromWiki()
    {
        var data = await LoadAsync(url => WikiResponses.FirstOrDefault(item => url.EndsWith(item.Key, StringComparison.Ordinal)).Value
                                          ?? """{"retcode":0,"data":{"list":[{"list":[]}]}}""");
        var added = data.Characters["新角色"];
        Assert.Equal((5, "水", "法器", "公平", "新周本材料", "幽光星星", "新首领材料"),
            (added.Rarity, added.Element, added.WeaponType, added.TalentSeries, added.WeeklyMaterial, added.Specialty, added.BossMaterial));
        Assert.Equal(["异海"], added.MonsterSeries);
        Assert.Equal(("新首领", "新秘境"), (data.MaterialSources["新首领材料"], data.MaterialSources["新周本材料"]));
        Assert.StartsWith("https://example.com/calculator-new.png", added.Icon);
        Assert.StartsWith("https://example.com/calculator-boss.png", data.FindIcon(["新首领材料"]));
        // 计算器没有返回的不使用观测枢的图标；已经有图标的不改变
        Assert.Null(data.FindIcon(["新周本材料"]));
        Assert.Equal(CultivationData.BuiltIn.FindIcon(["幽光星星"]), data.FindIcon(["幽光星星"]));
        Assert.Equal(0, data.GetOrder(["没有收录"]));
        Assert.Equal(0, data.GetOrder(["任务道具"]));
        Assert.DoesNotContain("旅行者·水", data.Characters.Keys);

        var old = CultivationData.BuiltIn.Characters["爱诺"];
        Assert.Equal((old.Icon, old.Order, old.ReleaseDate, old.TalentSeries, old.Element), (data.Characters["爱诺"].Icon, data.Characters["爱诺"].Order,
            data.Characters["爱诺"].ReleaseDate, data.Characters["爱诺"].TalentSeries, data.Characters["爱诺"].Element));
        // 浏览角色时在所属地区中排在最前
        var group = new QuickRunIndex(new QuickRunIndexSource { Cultivation = data }).Browse(QuickRunCategory.Characters)
            .Single(item => item.Results.Any(result => result.Character == added));
        Assert.Equal(added, group.Results[0].Character);
    }

    /// <summary>错误页面、空结果和断网时沿用内置资料。</summary>
    [Theory]
    [InlineData("<html></html>")]
    [InlineData("""{"data":null,"message":"内容不存在","retcode":-2010}""")]
    [InlineData(null)]
    public async Task Catalog_KeepsBuiltInWhenUnavailable(string? content)
    {
        var data = await LoadAsync(_ => content);
        Assert.Equal(CultivationData.BuiltIn.Characters.Keys.Order(), data.Characters.Keys.Order());
        Assert.Equal("北风狼", data.MaterialSources["北风之尾"]);
    }

    /// <summary>用指定的响应更新一次资料。</summary>
    /// <param name="respond">按地址给出响应内容；null 表示断网。</param>
    private static async Task<CultivationData> LoadAsync(Func<string, string?> respond)
    {
        var catalog = new CultivationCatalog(new RoutedClientFactory(respond), new ResinEventCalendarTests.PassThroughCache(),
            NullLogger<CultivationCatalog>.Instance);
        var data = await catalog.LoadAsync();
        Assert.Same(data, catalog.Current);
        return data;
    }

    /// <summary>按地址返回内容的客户端工厂，不访问网络。</summary>
    /// <param name="respond">按地址给出响应内容；null 表示断网。</param>
    private sealed class RoutedClientFactory(Func<string, string?> respond) : HttpMessageHandler, IHttpClientFactory
    {
        /// <inheritdoc />
        public HttpClient CreateClient(string name) => new(this, false);

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // 养成计算器没有来源页时返回 403
            if (request.RequestUri!.AbsoluteUri.Contains("e20200928calculate", StringComparison.Ordinal) && request.Headers.Referrer is null)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
            return respond(request.RequestUri.AbsoluteUri) is { } content
                ? Task.FromResult(new HttpResponseMessage { Content = new StringContent(content) })
                : throw new HttpRequestException("断网");
        }
    }
}
