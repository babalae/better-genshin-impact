using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;
using BetterGenshinImpact.GameTask.AutoFight.Config;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.GameTask.AutoWood;
using BetterGenshinImpact.GameTask.CharacterDevelopment;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.I18n;
using Newtonsoft.Json;
using System.Reflection;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.I18n
{
    public class GameTextServiceTests
    {
        private static readonly string Directory = Path.Combine(AppContext.BaseDirectory, "GameTask", "I18n");

        private static GameTextService CreateSut() => new(Directory, new FakeLogger());

        private static IReadOnlyList<string> AllKeys()
        {
            var keys = new List<string>();
            Collect(typeof(GameTextKeys), keys);
            return keys;

            static void Collect(Type type, List<string> keys)
            {
                keys.AddRange(type.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                    .Select(f => (string)f.GetRawConstantValue()!));
                foreach (var nested in type.GetNestedTypes(BindingFlags.Public))
                {
                    Collect(nested, keys);
                }
            }
        }

        [Fact]
        public void GameTextKeys_ShouldBeUnique()
        {
            var keys = AllKeys();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }

        [Fact]
        public void EveryKey_ShouldExistInBaseLanguage()
        {
            var sut = CreateSut();
            var missing = AllKeys().Where(k => !sut.TryGet(k, GameTextService.BaseLanguage, out _)).ToList();
            Assert.Empty(missing);
        }

        [Theory]
        [MemberData(nameof(Languages))]
        public void JsonFile_ShouldOnlyContainRegisteredNonEmptyKeys(string language)
        {
            var json = File.ReadAllText(Path.Combine(Directory, $"{language}.json"));
            var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            Assert.NotNull(table);
            Assert.Empty(table.Keys.Except(AllKeys()));
            Assert.DoesNotContain(table.Values, string.IsNullOrEmpty);
        }

        public static IEnumerable<object[]> Languages() => GameTextService.BuiltinLanguages.Select(l => new object[] { l.Code });

        [Theory]
        [InlineData("zh-Hans", "(挑战|达成)")]
        [InlineData("zh-Hant", "(挑戰|達成)")]
        [InlineData("en", "(Challenge|Completed)")]
        public void Get_ShouldReturnLanguageValue(string language, string expected)
        {
            Assert.Equal(expected, CreateSut().Get(GameTextKeys.Domain.ChallengeCompleted, language));
        }

        [Fact]
        public void Get_MissingInLanguage_ShouldFallbackToBaseLanguage()
        {
            Assert.Equal("快速编队", CreateSut().Get(GameTextKeys.Domain.QuickSetup, "en"));
        }

        [Theory]
        [InlineData("ja")]
        [InlineData("ru")]
        [InlineData(null)]
        public void Get_UnsupportedLanguage_ShouldUseBaseLanguage(string? language)
        {
            Assert.Equal("复苏", CreateSut().Get(GameTextKeys.Common.Revive, language));
        }

        [Theory]
        [InlineData("en-US", "(Challenge|Completed)")]
        [InlineData("zh-CN", "(挑战|达成)")]
        [InlineData("zh-TW", "(挑戰|達成)")]
        public void Get_RegionalLanguage_ShouldUseParentLanguage(string language, string expected)
        {
            Assert.Equal(expected, CreateSut().Get(GameTextKeys.Domain.ChallengeCompleted, language));
        }

        [Fact]
        public void Get_MissingDirectory_ShouldNotThrow()
        {
            var sut = new GameTextService(Path.Combine(Directory, "not-exists"), new FakeLogger());
            Assert.Equal(GameTextKeys.Common.Revive, sut.Get(GameTextKeys.Common.Revive, "en"));
        }

        [Fact]
        public void AddPluginLanguages_NewLanguage_ShouldBeAvailableAndFallbackToBaseLanguage()
        {
            var sut = CreateSut();
            var changed = 0;
            sut.LanguagesChanged += (_, _) => changed++;

            sut.AddPluginLanguages("lang_it", [Pack("it", "Italiano", (GameTextKeys.Common.Revive, "Rianima"))]);

            Assert.Equal(1, changed);
            Assert.True(sut.IsAvailable("it"));
            Assert.Contains(sut.Languages, l => l is { Code: "it", DisplayName: "Italiano" });
            Assert.Equal("Rianima", sut.Get(GameTextKeys.Common.Revive, "it"));
            // 地区变体沿父区域找到插件语言
            Assert.Equal("Rianima", sut.Get(GameTextKeys.Common.Revive, "it-IT"));
            // 插件缺少的条目回退到基准语言
            Assert.Equal("快速编队", sut.Get(GameTextKeys.Domain.QuickSetup, "it"));
        }

        [Fact]
        public void AddPluginLanguages_BuiltinLanguage_ShouldOverrideThenFallbackToBuiltin()
        {
            var sut = CreateSut();
            sut.AddPluginLanguages("lang_en", [Pack("en", "English (plugin)", (GameTextKeys.Common.Revive, "Revive!"))]);

            Assert.Equal("Revive!", sut.Get(GameTextKeys.Common.Revive, "en"));
            // 插件缺少的条目取内置文本
            Assert.Equal("(Challenge|Completed)", sut.Get(GameTextKeys.Domain.ChallengeCompleted, "en"));
            // 被覆盖的内置语言保持原位置和名称，不重复出现
            Assert.Equal(GameTextService.BuiltinLanguages, sut.Languages);
        }

        [Fact]
        public void AddPluginLanguages_SameCode_ShouldUseLastRegistered()
        {
            var sut = CreateSut();
            sut.AddPluginLanguages("a", [Pack("it", "Italiano A", (GameTextKeys.Common.Revive, "A"))]);
            sut.AddPluginLanguages("b", [Pack("it", "Italiano B", (GameTextKeys.Common.Revive, "B"))]);
            Assert.Equal("B", sut.Get(GameTextKeys.Common.Revive, "it"));

            sut.RemovePluginLanguages("b");
            Assert.Equal("A", sut.Get(GameTextKeys.Common.Revive, "it"));
        }

        [Fact]
        public void RemovePluginLanguages_ShouldFallbackToBaseLanguage()
        {
            var sut = CreateSut();
            sut.AddPluginLanguages("lang_it", [Pack("it", "Italiano", (GameTextKeys.Common.Revive, "Rianima"))]);
            var changed = 0;
            sut.LanguagesChanged += (_, _) => changed++;

            sut.RemovePluginLanguages("lang_it");
            // 没有登记过的来源不触发变化
            sut.RemovePluginLanguages("lang_it");
            sut.AddPluginLanguages("other", []);

            Assert.Equal(1, changed);
            Assert.False(sut.IsAvailable("it"));
            Assert.Equal(GameTextService.BuiltinLanguages, sut.Languages);
            Assert.Equal("复苏", sut.Get(GameTextKeys.Common.Revive, "it"));
            Assert.Equal(GameTextService.BaseLanguage, sut.GetEffectiveLanguage("it"));
        }

        [Fact]
        public void EveryKey_ShouldExistInTraditionalChinese()
        {
            var sut = CreateSut();
            var missing = AllKeys().Where(k => !sut.TryGet(k, "zh-Hant", out _)).ToList();
            Assert.Empty(missing);
        }

        [Theory]
        [InlineData(GameTextKeys.Domain.MatchingChallenge, "配對挑戰")]
        [InlineData(GameTextKeys.Artifact.AffixUnactivated, "待啟動")]
        [InlineData(GameTextKeys.LeyLine.RevitalizeVerb, "活化")]
        [InlineData(GameTextKeys.LeyLine.RevitalizeBlossom, "活化地脈之花")]
        [InlineData(GameTextKeys.LeyLine.ChooseRevitalizeMethod, "選擇活化方式")]
        [InlineData(GameTextKeys.StygianOnslaught.NormalChallenge, "一般挑戰")]
        [InlineData(GameTextKeys.Resin.Replenish, "補充")]
        [InlineData(GameTextKeys.MapPickup.LightChest, "光映的寶箱")]
        [InlineData(GameTextKeys.AutoPick.Salt, "鹽")]
        [InlineData(GameTextKeys.Element.Anemo, "風")]
        [InlineData(GameTextKeys.WeaponType.Sword, "單手劍")]
        [InlineData(GameTextKeys.WeaponType.Claymore, "雙手劍")]
        [InlineData(GameTextKeys.WeaponType.Polearm, "長柄武器")]
        [InlineData(GameTextKeys.Character.AttributeTab, "屬性")]
        [InlineData(GameTextKeys.Character.TalentTab, "天賦")]
        [InlineData(GameTextKeys.Combat.ReactionVaporize, "蒸發")]
        [InlineData(GameTextKeys.TrainingGuide.NoTargets, "目前暫無可獲得的培養素材")]
        [InlineData(GameTextKeys.TrainingGuide.InventoryLabel, "目前擁有")]
        [InlineData(GameTextKeys.Crafting.MaterialTypeCharacterAndWeapon, "角色與武器培養素材")]
        [InlineData(GameTextKeys.Crafting.BonusMaterialReturn, "機率歸還素材")]
        [InlineData(GameTextKeys.Crafting.BonusDoubleOutput, "機率額外產出")]
        [InlineData(GameTextKeys.Crafting.BonusDoubleOutputEffect, "獲得兩倍產出")]
        [InlineData(GameTextKeys.Crafting.BonusMaterialReturnEffect, "歸還部分合成材料")]
        public void Get_TraditionalChinese_ShouldReturnVerifiedClientTerms(string key, string expected)
        {
            Assert.Equal(expected, CreateSut().Get(key, "zh-Hant"));
        }

        [Theory]
        [InlineData("芙寧娜", "芙宁娜")]
        [InlineData("鍾離", "钟离")]
        [InlineData("楓原萬葉", "枫原万叶")]
        [InlineData("亞蘿伊", "埃洛伊")]
        [InlineData("白朮", "白术")]
        [InlineData("蘿莎莉亞", "罗莎莉亚")]
        [InlineData("希諾寧", "希诺宁")]
        [InlineData("瑪薇卡", "玛薇卡")]
        public void CombatAvatarAlias_TraditionalChinese_ShouldResolveToStandardName(string chtName, string expectedStandard)
        {
            Assert.True(DefaultAutoFightConfig.TryAvatarAliasToStandardName(chtName, out var resolved));
            Assert.Equal(expectedStandard, resolved);

            var target = CharacterSelectionHelper.CreateTarget(chtName);
            Assert.Equal(expectedStandard, target.Name);
            Assert.True(target.MatchesDisplayText(chtName));
        }

        [Fact]
        public void WeaponNameMatcher_TraditionalChinese_ShouldMatchCanonicalWeapon()
        {
            var weaponMap = WeaponNameMatcher.LoadLocalizedWeaponMap("zh-Hant");
            Assert.True(weaponMap.Count >= 180);
            Assert.Equal("万世流涌大典", weaponMap["萬世流湧大典"]);
            Assert.Equal("「渔获」", weaponMap["「漁獲」"]);
            // 区域码 zh-TW 应通过有效语言回退到 zh-Hant
            Assert.Equal("万世流涌大典", WeaponNameMatcher.LoadLocalizedWeaponMap("zh-TW")["萬世流湧大典"]);

            var sampleWeapons = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["法器"] = ["万世流涌大典", "试作金珀"]
            };
            var match = WeaponNameMatcher.MatchClosest("萬世流湧大典", "法器", sampleWeapons, weaponMap);
            Assert.Equal("万世流涌大典", match.Name);
            Assert.Equal(0, match.Distance);
            Assert.True(match.IsReliable);
        }

        [Fact]
        public void TrainingGuideLocalization_TraditionalChinese_ShouldMapDomainsEntriesAndMaterials()
        {
            Assert.Equal("塞西莉亚苗圃", TrainingGuideLocalization.ToCanonicalDomainName("塞西莉亞苗圃", "zh-Hant"));
            Assert.Equal("塞西莉亚苗圃", TrainingGuideLocalization.ToCanonicalDomainName("塞西莉亞苗圃", "zh-TW"));
            Assert.Equal("塞西莉亚苗圃（蒙德）", TrainingGuideLocalization.ToCanonicalDomainName("塞西莉亞苗圃（蒙德）", "zh-Hant"));
            Assert.Equal("炼武秘境：水光之城", TrainingGuideLocalization.ToCanonicalEntryName("煉武秘境：水光之城", "zh-Hant"));
            Assert.Equal("「乐园」的哲学", TrainingGuideLocalization.ToCanonicalMaterialName("「樂園」的哲學", "zh-Hant"));
        }

        [Fact]
        public void AutoPickFuzzyMatcher_LocalizedRuleShouldOverrideBaseAndRespectExclusion()
        {
            var baseRules = new Dictionary<string, string?>
            {
                ["名刀〇"] = "名刀镡",
                ["影打刀〇"] = "影打刀镡"
            };
            var localizedRules = new Dictionary<string, string?>
            {
                ["名刀〇"] = "名刀鐔",
                ["影打刀〇"] = "影打刀鐔"
            };

            // 繁体规则应覆盖同名基础模式
            var pickListWithBoth = new HashSet<string>(StringComparer.Ordinal) { "名刀镡", "名刀鐔", "影打刀镡", "影打刀鐔" };
            var matcher = AutoPickTrigger.BuildFuzzyMatcher([baseRules, localizedRules], pickListWithBoth);
            Assert.True(matcher.TryMatch("名刀错", out var matched));
            Assert.Equal("名刀鐔", matched.Text);

            // 用户排除繁体“名刀鐔”后，不得回退命中基础简体规则“名刀镡”
            var pickListExcludingTsuba = new HashSet<string>(StringComparer.Ordinal) { "名刀镡", "影打刀镡", "影打刀鐔" };
            var matcherAfterExclude = AutoPickTrigger.BuildFuzzyMatcher([baseRules, localizedRules], pickListExcludingTsuba);
            Assert.False(matcherAfterExclude.TryMatch("名刀错", out _));
            Assert.True(matcherAfterExclude.TryMatch("影打刀错", out var matchedOther));
            Assert.Equal("影打刀鐔", matchedOther.Text);
        }

        [Fact]
        public void CraftMaterialTask_TraditionalChinese_ShouldLocalizeTypesAndBonuses()
        {
            Assert.Equal("角色與武器培養素材", CraftMaterialTask.LocalizeMaterialType("角色与武器培养素材", "zh-Hant"));
            Assert.Equal("角色天賦素材", CraftMaterialTask.LocalizeMaterialType("角色天赋素材", "zh-Hant"));
            Assert.Equal("藥劑", CraftMaterialTask.LocalizeMaterialType("药剂", "zh-Hant"));
            Assert.Equal("機率歸還素材", CraftMaterialTask.LocalizeBonusType("概率返还素材", "zh-Hant"));
            Assert.Equal("機率額外產出", CraftMaterialTask.LocalizeBonusType("概率额外产出", "zh-Hant"));
        }

        [Theory]
        [InlineData("楓木", "枫木")]
        [InlineData("懸鈴木", "悬铃木")]
        [InlineData("竹節", "竹节")]
        [InlineData("灰灰樓林木", "灰灰楼林木")]
        [InlineData("白栗櫟木", "白栗栎木")]
        [InlineData("杉木", "杉木")]
        public void AutoWoodTask_TraditionalChinese_ShouldResolveCanonicalWoodName(string input, string expected)
        {
            Assert.True(AutoWoodTask.TryResolveWoodName(input, out var canonical));
            Assert.Equal(expected, canonical);
        }

        [Fact]
        public void AutoPickLocalizedOverlayFiles_TraditionalChinese_ShouldLoad()
        {
            var pickDir = Path.Combine(Directory, "Pick");
            var black = JsonConvert.DeserializeObject<HashSet<string>>(File.ReadAllText(Path.Combine(pickDir, "zh-Hant.black.json")));
            var white = JsonConvert.DeserializeObject<HashSet<string>>(File.ReadAllText(Path.Combine(pickDir, "zh-Hant.white.json")));
            var fuzzy = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(Path.Combine(pickDir, "zh-Hant.fuzzy_white.json")));

            Assert.NotNull(black);
            Assert.NotNull(white);
            Assert.NotNull(fuzzy);
            Assert.Contains("烹飪", black);
            Assert.Contains("接觸地脈之花", black);
            Assert.Contains("鹽", white);
            Assert.Equal("名刀鐔", fuzzy["名刀〇"]);
        }

        /// <summary>
        /// 构造一个插件游戏语言。
        /// </summary>
        private static GameTextPack Pack(string code, string displayName, params (string Key, string Value)[] entries)
        {
            return new GameTextPack(code, displayName, entries.ToDictionary(e => e.Key, e => e.Value));
        }
    }
}
