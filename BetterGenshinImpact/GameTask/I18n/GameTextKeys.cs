namespace BetterGenshinImpact.GameTask.I18n;

/// <summary>
/// 游戏内识别文本的 key，取值见 <see cref="GameTextService"/>，文本表位于 GameTask/I18n/{language}.json。
/// key 为英文语义标识，格式为 &lt;模块&gt;.&lt;名称&gt;；注释为 zh-Hans 的值。
/// 新增 key 时必须同时在 zh-Hans.json 中登记。
/// </summary>
public static class GameTextKeys
{
    /// <summary>地图遮罩识别的拾取提示与交互名称。</summary>
    public static class MapPickup
    {
        /// <summary>风神瞳</summary>
        public const string Anemoculus = "MapPickup.Anemoculus";

        /// <summary>岩神瞳</summary>
        public const string Geoculus = "MapPickup.Geoculus";

        /// <summary>雷神瞳</summary>
        public const string Electroculus = "MapPickup.Electroculus";

        /// <summary>草神瞳</summary>
        public const string Dendroculus = "MapPickup.Dendroculus";

        /// <summary>水神瞳</summary>
        public const string Hydroculus = "MapPickup.Hydroculus";

        /// <summary>火神瞳</summary>
        public const string Pyroculus = "MapPickup.Pyroculus";

        /// <summary>月神瞳</summary>
        public const string Lunoculus = "MapPickup.Lunoculus";

        /// <summary>冰神瞳</summary>
        public const string Cryoculus = "MapPickup.Cryoculus";

        /// <summary>普通的宝箱</summary>
        public const string CommonChest = "MapPickup.CommonChest";

        /// <summary>精致的宝箱</summary>
        public const string ExquisiteChest = "MapPickup.ExquisiteChest";

        /// <summary>珍贵的宝箱</summary>
        public const string PreciousChest = "MapPickup.PreciousChest";

        /// <summary>华丽的宝箱</summary>
        public const string LuxuriousChest = "MapPickup.LuxuriousChest";

        /// <summary>奇馈宝箱</summary>
        public const string RemarkableChest = "MapPickup.RemarkableChest";

        /// <summary>光映的宝箱</summary>
        public const string LightChest = "MapPickup.LightChest";

        /// <summary>散失的</summary>
        public const string LostPrefix = "MapPickup.LostPrefix";

        /// <summary>开启</summary>
        public const string OpenPrefix = "MapPickup.OpenPrefix";

        /// <summary>打开</summary>
        public const string OpenAltPrefix = "MapPickup.OpenAltPrefix";
    }

    public static class Common
    {
        /// <summary>复苏</summary>
        public const string Revive = "Common.Revive";

        /// <summary>委托</summary>
        public const string Commissions = "Common.Commissions";

        /// <summary>跳过</summary>
        public const string Skip = "Common.Skip";

        /// <summary>点击任意位置关闭</summary>
        public const string ClickAnywhereToClose = "Common.ClickAnywhereToClose";

        /// <summary>使用</summary>
        public const string Use = "Common.Use";

        /// <summary>取消</summary>
        public const string Cancel = "Common.Cancel";

        /// <summary>确认</summary>
        public const string Confirm = "Common.Confirm";

        /// <summary>返回</summary>
        public const string Back = "Common.Back";

        /// <summary>筛选</summary>
        public const string Filter = "Common.Filter";

        /// <summary>停止</summary>
        public const string Stop = "Common.Stop";

        /// <summary>已结束</summary>
        public const string Ended = "Common.Ended";

        /// <summary>获得</summary>
        public const string Obtained = "Common.Obtained";

        /// <summary>快捷使用</summary>
        public const string QuickUse = "Common.QuickUse";

        /// <summary>使用数量</summary>
        public const string QuantityUsed = "Common.QuantityUsed";

        /// <summary>点击空白区域继续</summary>
        public const string ClickBlankAreaToContinue = "Common.ClickBlankAreaToContinue";

        /// <summary>角色选择</summary>
        public const string CharacterSelection = "Common.CharacterSelection";

        /// <summary>进入</summary>
        public const string Enter = "Common.Enter";

        /// <summary>离开</summary>
        public const string Leave = "Common.Leave";

        /// <summary>替换</summary>
        public const string Replace = "Common.Replace";

        /// <summary>卸下</summary>
        public const string Unequip = "Common.Unequip";
    }

    public static class Resin
    {
        /// <summary>原粹树脂</summary>
        public const string Original = "Resin.Original";

        /// <summary>浓缩树脂</summary>
        public const string Condensed = "Resin.Condensed";

        /// <summary>须臾树脂</summary>
        public const string Transient = "Resin.Transient";

        /// <summary>脆弱树脂</summary>
        public const string Fragile = "Resin.Fragile";

        /// <summary>补充原粹树脂</summary>
        public const string ReplenishOriginal = "Resin.ReplenishOriginal";

        /// <summary>数量不足</summary>
        public const string Insufficient = "Resin.Insufficient";

        /// <summary>树脂</summary>
        public const string Keyword = "Resin.Keyword";

        /// <summary>原粹</summary>
        public const string OriginalShort = "Resin.OriginalShort";

        /// <summary>补充</summary>
        public const string Replenish = "Resin.Replenish";

        /// <summary>使用原粹树脂</summary>
        public const string UseOriginal = "Resin.UseOriginal";

        /// <summary>原粹树脂已完全恢复</summary>
        public const string FullyReplenished = "Resin.FullyReplenished";

        /// <summary>全部恢复</summary>
        public const string FullRecovery = "Resin.FullRecovery";

        /// <summary>双倍</summary>
        public const string DoubleReward = "Resin.DoubleReward";
    }

    public static class Domain
    {
        /// <summary>(挑战|达成)</summary>
        public const string ChallengeCompleted = "Domain.ChallengeCompleted";

        /// <summary>(自动|退出)</summary>
        public const string AutoLeaving = "Domain.AutoLeaving";

        /// <summary>地脉异常</summary>
        public const string LeyLineDisorder = "Domain.LeyLineDisorder";

        /// <summary>匹配挑战</summary>
        public const string MatchingChallenge = "Domain.MatchingChallenge";

        /// <summary>快速编队</summary>
        public const string QuickSetup = "Domain.QuickSetup";

        /// <summary>限时全部开放</summary>
        public const string LimitedTimeFullyOpen = "Domain.LimitedTimeFullyOpen";

        /// <summary>限时开放</summary>
        public const string LimitedTimeOpen = "Domain.LimitedTimeOpen";

        /// <summary>单人挑战</summary>
        public const string SinglePlayerChallenge = "Domain.SinglePlayerChallenge";

        /// <summary>开始挑战</summary>
        public const string StartChallenge = "Domain.StartChallenge";

        /// <summary>是否仍要.*挑战.*秘境</summary>
        public const string RetryPrompt = "Domain.RetryPrompt";

        /// <summary>石化古树</summary>
        public const string PetrifiedTree = "Domain.PetrifiedTree";

        /// <summary>秘境入口</summary>
        public const string Entrance = "Domain.Entrance";

        /// <summary>挑战失败</summary>
        public const string ChallengeFailed = "Domain.ChallengeFailed";

        /// <summary>重新挑战</summary>
        public const string ChallengeAgain = "Domain.ChallengeAgain";
    }

    public static class Artifact
    {
        /// <summary>快速选择</summary>
        public const string QuickSelect = "Artifact.QuickSelect";

        /// <summary>1星圣遗物</summary>
        public const string Star1 = "Artifact.Star1";

        /// <summary>2星圣遗物</summary>
        public const string Star2 = "Artifact.Star2";

        /// <summary>3星圣遗物</summary>
        public const string Star3 = "Artifact.Star3";

        /// <summary>4星圣遗物</summary>
        public const string Star4 = "Artifact.Star4";

        /// <summary>待激活</summary>
        public const string AffixUnactivated = "Artifact.AffixUnactivated";

        public static class Affix
        {
            /// <summary>攻击力</summary>
            public const string ATK = "Artifact.Affix.ATK";

            /// <summary>防御力</summary>
            public const string DEF = "Artifact.Affix.DEF";

            /// <summary>生命值</summary>
            public const string HP = "Artifact.Affix.HP";

            /// <summary>暴击率</summary>
            public const string CRITRate = "Artifact.Affix.CRITRate";

            /// <summary>暴击伤害</summary>
            public const string CRITDMG = "Artifact.Affix.CRITDMG";

            /// <summary>元素精通</summary>
            public const string ElementalMastery = "Artifact.Affix.ElementalMastery";

            /// <summary>元素充能效率</summary>
            public const string EnergyRecharge = "Artifact.Affix.EnergyRecharge";

            /// <summary>治疗加成</summary>
            public const string HealingBonus = "Artifact.Affix.HealingBonus";

            /// <summary>物理伤害加成</summary>
            public const string PhysicalDMGBonus = "Artifact.Affix.PhysicalDMGBonus";

            /// <summary>火元素伤害加成</summary>
            public const string PyroDMGBonus = "Artifact.Affix.PyroDMGBonus";

            /// <summary>水元素伤害加成</summary>
            public const string HydroDMGBonus = "Artifact.Affix.HydroDMGBonus";

            /// <summary>草元素伤害加成</summary>
            public const string DendroDMGBonus = "Artifact.Affix.DendroDMGBonus";

            /// <summary>雷元素伤害加成</summary>
            public const string ElectroDMGBonus = "Artifact.Affix.ElectroDMGBonus";

            /// <summary>风元素伤害加成</summary>
            public const string AnemoDMGBonus = "Artifact.Affix.AnemoDMGBonus";

            /// <summary>冰元素伤害加成</summary>
            public const string CryoDMGBonus = "Artifact.Affix.CryoDMGBonus";

            /// <summary>岩元素伤害加成</summary>
            public const string GeoDMGBonus = "Artifact.Affix.GeoDMGBonus";
        }
    }

    public static class Fishing
    {
        /// <summary>钓鱼</summary>
        public const string Fish = "Fishing.Fish";

        /// <summary>上钩</summary>
        public const string Bite = "Fishing.Bite";
    }

    public static class Map
    {
        public static class Area
        {
            /// <summary>蒙德</summary>
            public const string Mondstadt = "Map.Area.Mondstadt";

            /// <summary>璃月</summary>
            public const string Liyue = "Map.Area.Liyue";

            /// <summary>稻妻</summary>
            public const string Inazuma = "Map.Area.Inazuma";

            /// <summary>须弥</summary>
            public const string Sumeru = "Map.Area.Sumeru";

            /// <summary>枫丹</summary>
            public const string Fontaine = "Map.Area.Fontaine";

            /// <summary>纳塔</summary>
            public const string Natlan = "Map.Area.Natlan";

            /// <summary>挪德卡莱</summary>
            public const string NodKrai = "Map.Area.NodKrai";

            /// <summary>至冬</summary>
            public const string Snezhnaya = "Map.Area.Snezhnaya";

            /// <summary>尘歌壶</summary>
            public const string SereniteaPot = "Map.Area.SereniteaPot";
        }
    }

    public static class Rewards
    {
        /// <summary>今日奖励已领取</summary>
        public const string DailyClaimed = "Rewards.DailyClaimed";

        /// <summary>每日委托奖励</summary>
        public const string DailyCommissionRewards = "Rewards.DailyCommissionRewards";
    }

    public static class BattlePass
    {
        /// <summary>一键</summary>
        public const string OneClick = "BattlePass.OneClick";

        /// <summary>领取</summary>
        public const string Claim = "BattlePass.Claim";
    }

    public static class Guild
    {
        /// <summary>凯瑟琳</summary>
        public const string Katheryne = "Guild.Katheryne";

        /// <summary>每日</summary>
        public const string Daily = "Guild.Daily";

        /// <summary>探索</summary>
        public const string Expedition = "Guild.Expedition";

        /// <summary>派遣</summary>
        public const string Dispatch = "Guild.Dispatch";

        /// <summary>探险完成</summary>
        public const string ExpeditionCompleted = "Guild.ExpeditionCompleted";

        /// <summary>探险中</summary>
        public const string ExpeditionInProgress = "Guild.ExpeditionInProgress";

        /// <summary>选择角色</summary>
        public const string SelectCharacter = "Guild.SelectCharacter";

        /// <summary>时间缩短</summary>
        public const string ExpeditionTimeReduced = "Guild.ExpeditionTimeReduced";

        /// <summary>奖励增加</summary>
        public const string ExpeditionRewardIncreased = "Guild.ExpeditionRewardIncreased";

        /// <summary>暂无加成</summary>
        public const string ExpeditionNoBonus = "Guild.ExpeditionNoBonus";
    }

    public static class Crafting
    {
        /// <summary>合成</summary>
        public const string Craft = "Crafting.Craft";

        /// <summary>角色与武器培养素材</summary>
        public const string MaterialTypeCharacterAndWeapon = "Crafting.MaterialTypeCharacterAndWeapon";

        /// <summary>角色天赋素材</summary>
        public const string MaterialTypeCharacterTalent = "Crafting.MaterialTypeCharacterTalent";

        /// <summary>药剂</summary>
        public const string MaterialTypePotion = "Crafting.MaterialTypePotion";

        /// <summary>鱼饵</summary>
        public const string MaterialTypeBait = "Crafting.MaterialTypeBait";

        /// <summary>概率返还素材</summary>
        public const string BonusMaterialReturn = "Crafting.BonusMaterialReturn";

        /// <summary>概率额外产出</summary>
        public const string BonusDoubleOutput = "Crafting.BonusDoubleOutput";

        /// <summary>获得2倍产出</summary>
        public const string BonusDoubleOutputEffect = "Crafting.BonusDoubleOutputEffect";

        /// <summary>返还部分合成材料</summary>
        public const string BonusMaterialReturnEffect = "Crafting.BonusMaterialReturnEffect";
    }

    public static class SereniteaPot
    {
        /// <summary>阿圆</summary>
        public const string Ayuan = "SereniteaPot.Ayuan";

        /// <summary>壶灵</summary>
        public const string Tubby = "SereniteaPot.Tubby";

        /// <summary>&lt;壶灵&gt;</summary>
        public const string TubbyTitle = "SereniteaPot.TubbyTitle";

        /// <summary>信任</summary>
        public const string Trust = "SereniteaPot.Trust";

        /// <summary>洞天百宝</summary>
        public const string RealmDepot = "SereniteaPot.RealmDepot";

        /// <summary>无法领取好感经验</summary>
        public const string CannotClaimCompanionshipExp = "SereniteaPot.CannotClaimCompanionshipExp";

        /// <summary>妙香林</summary>
        public const string RealmSublimeSpicewood = "SereniteaPot.RealmSublimeSpicewood";

        /// <summary>清琼岛</summary>
        public const string RealmCoolIsle = "SereniteaPot.RealmCoolIsle";

        /// <summary>绘绮庭</summary>
        public const string RealmSilkenCourtyard = "SereniteaPot.RealmSilkenCourtyard";

        /// <summary>旋流屿</summary>
        public const string RealmSwirlingIsles = "SereniteaPot.RealmSwirlingIsles";
    }

    public static class RedeemCode
    {
        /// <summary>兑换成功</summary>
        public const string Succeeded = "RedeemCode.Succeeded";

        /// <summary>已被使用</summary>
        public const string Used = "RedeemCode.Used";

        /// <summary>已过期</summary>
        public const string Expired = "RedeemCode.Expired";

        /// <summary>无效的兑换码</summary>
        public const string Invalid = "RedeemCode.Invalid";

        /// <summary>尚未开启</summary>
        public const string NotOpen = "RedeemCode.NotOpen";

        /// <summary>账户</summary>
        public const string AccountTab = "RedeemCode.AccountTab";

        /// <summary>前往兑换</summary>
        public const string RedeemNow = "RedeemCode.RedeemNow";

        /// <summary>兑换奖励</summary>
        public const string RedeemRewardTitle = "RedeemCode.RedeemRewardTitle";

        /// <summary>粘贴</summary>
        public const string Paste = "RedeemCode.Paste";

        /// <summary>清除</summary>
        public const string Clear = "RedeemCode.Clear";
    }

    /// <summary>地脉之花与地脉衍出相关交互及领奖弹窗文案。</summary>
    public static class LeyLine
    {
        /// <summary>接触</summary>
        public const string Contact = "LeyLine.Contact";

        /// <summary>地脉</summary>
        public const string Keyword = "LeyLine.Keyword";

        /// <summary>之花</summary>
        public const string BlossomSuffix = "LeyLine.BlossomSuffix";

        /// <summary>地脉之花</summary>
        public const string Blossom = "LeyLine.Blossom";

        /// <summary>衍出</summary>
        public const string Outcrop = "LeyLine.Outcrop";

        /// <summary>溢口</summary>
        public const string Deposit = "LeyLine.Deposit";

        /// <summary>激活</summary>
        public const string RevitalizeVerb = "LeyLine.RevitalizeVerb";

        /// <summary>激活地脉之花</summary>
        public const string RevitalizeBlossom = "LeyLine.RevitalizeBlossom";

        /// <summary>选择激活方式</summary>
        public const string ChooseRevitalizeMethod = "LeyLine.ChooseRevitalizeMethod";

        /// <summary>挑战达成</summary>
        public const string ChallengeCompleted = "LeyLine.ChallengeCompleted";

        /// <summary>战斗胜利</summary>
        public const string BattleVictory = "LeyLine.BattleVictory";

        /// <summary>挑战成功</summary>
        public const string ChallengeSucceeded = "LeyLine.ChallengeSucceeded";

        /// <summary>打倒</summary>
        public const string DefeatKeyword = "LeyLine.DefeatKeyword";

        /// <summary>所有</summary>
        public const string AllKeyword = "LeyLine.AllKeyword";

        /// <summary>敌人</summary>
        public const string EnemyKeyword = "LeyLine.EnemyKeyword";
    }

    /// <summary>首领讨伐相关交互文案。</summary>
    public static class Boss
    {
        /// <summary>接触征讨之花</summary>
        public const string ContactTrounceBlossom = "Boss.ContactTrounceBlossom";
    }

    /// <summary>幽境危战界面与挑战选项文案。</summary>
    public static class StygianOnslaught
    {
        /// <summary>幽境危战</summary>
        public const string Title = "StygianOnslaught.Title";

        /// <summary>角色预览</summary>
        public const string CharacterPreview = "StygianOnslaught.CharacterPreview";

        /// <summary>活动一览</summary>
        public const string EventsOverview = "StygianOnslaught.EventsOverview";

        /// <summary>紊乱爆发期</summary>
        public const string DisturbanceOutbreak = "StygianOnslaught.DisturbanceOutbreak";

        /// <summary>前往挑战</summary>
        public const string GoToChallenge = "StygianOnslaught.GoToChallenge";

        /// <summary>困难</summary>
        public const string HardDifficulty = "StygianOnslaught.HardDifficulty";

        /// <summary>至危挑战</summary>
        public const string DireChallenge = "StygianOnslaught.DireChallenge";

        /// <summary>常规挑战</summary>
        public const string NormalChallenge = "StygianOnslaught.NormalChallenge";

        /// <summary>预设队伍</summary>
        public const string PresetParties = "StygianOnslaught.PresetParties";
    }

    /// <summary>队伍配置与角色切换按钮文案。</summary>
    public static class Party
    {
        /// <summary>换下</summary>
        public const string Remove = "Party.Remove";

        /// <summary>确认筛选</summary>
        public const string ConfirmFilter = "Party.ConfirmFilter";

        /// <summary>更换</summary>
        public const string Switch = "Party.Switch";

        /// <summary>加入</summary>
        public const string Deploy = "Party.Deploy";

        /// <summary>顺序</summary>
        public const string SortOrder = "Party.SortOrder";

        /// <summary>好感</summary>
        public const string Friendship = "Party.Friendship";

        /// <summary>当前状态不可进行队伍配置</summary>
        public const string SetupUnavailable = "Party.SetupUnavailable";

        /// <summary>元素共鸣</summary>
        public const string ElementalResonance = "Party.ElementalResonance";

        /// <summary>队伍配置</summary>
        public const string SetupTitle = "Party.SetupTitle";
    }

    /// <summary>活动与移涌双倍产出识别文案。</summary>
    public static class Events
    {
        /// <summary>地脉移涌</summary>
        public const string LeyLineOverflow = "Events.LeyLineOverflow";

        /// <summary>盛材移涌</summary>
        public const string AbundantMaterialOverflow = "Events.AbundantMaterialOverflow";

        /// <summary>精通移涌</summary>
        public const string OverflowingMastery = "Events.OverflowingMastery";

        /// <summary>祝圣移涌</summary>
        public const string OverflowingFavor = "Events.OverflowingFavor";

        /// <summary>多倍产出</summary>
        public const string DoubleDrops = "Events.DoubleDrops";

        /// <summary>已用完</summary>
        public const string Depleted = "Events.Depleted";
    }

    /// <summary>自动拾取特例与排除关键词。</summary>
    public static class AutoPick
    {
        /// <summary>盐</summary>
        public const string Salt = "AutoPick.Salt";

        /// <summary>糖</summary>
        public const string Sugar = "AutoPick.Sugar";

        /// <summary>长时间</summary>
        public const string DoNotPickLongTime = "AutoPick.DoNotPickLongTime";

        /// <summary>我在</summary>
        public const string DoNotPickNatlanSelf = "AutoPick.DoNotPickNatlanSelf";

        /// <summary>声望</summary>
        public const string DoNotPickReputation = "AutoPick.DoNotPickReputation";

        /// <summary>回声</summary>
        public const string DoNotPickEchoes = "AutoPick.DoNotPickEchoes";

        /// <summary>悬木人</summary>
        public const string DoNotPickScions = "AutoPick.DoNotPickScions";

        /// <summary>流泉</summary>
        public const string DoNotPickSprings = "AutoPick.DoNotPickSprings";

        /// <summary>聚所</summary>
        public const string DoNotPickMeetingPoint = "AutoPick.DoNotPickMeetingPoint";

        /// <summary>霜月</summary>
        public const string DoNotPickFrostmoon = "AutoPick.DoNotPickFrostmoon";

        /// <summary>坊</summary>
        public const string DoNotPickWorkshopSuffix = "AutoPick.DoNotPickWorkshopSuffix";

        /// <summary>叮铃</summary>
        public const string DoNotPickClinkClank = "AutoPick.DoNotPickClinkClank";

        /// <summary>眶螂（哐啷的 OCR 变体）</summary>
        public const string DoNotPickClinkClankAlt = "AutoPick.DoNotPickClinkClankAlt";

        /// <summary>蛋卷</summary>
        public const string DoNotPickEggroll = "AutoPick.DoNotPickEggroll";

        /// <summary>西风戍垒</summary>
        public const string DoNotPickWestwind = "AutoPick.DoNotPickWestwind";

        /// <summary>西风成垒（OCR 变体）</summary>
        public const string DoNotPickWestwindOcr = "AutoPick.DoNotPickWestwindOcr";

        /// <summary>望崖营壁</summary>
        public const string DoNotPickCliffwatch = "AutoPick.DoNotPickCliffwatch";

        /// <summary>魔女的花园</summary>
        public const string DoNotPickWitchGarden = "AutoPick.DoNotPickWitchGarden";

        /// <summary>月谕圣牌</summary>
        public const string DoNotPickLunarArcana = "AutoPick.DoNotPickLunarArcana";
    }

    /// <summary>元素筛选名称。</summary>
    public static class Element
    {
        /// <summary>风</summary>
        public const string Anemo = "Element.Anemo";

        /// <summary>岩</summary>
        public const string Geo = "Element.Geo";

        /// <summary>雷</summary>
        public const string Electro = "Element.Electro";

        /// <summary>草</summary>
        public const string Dendro = "Element.Dendro";

        /// <summary>水</summary>
        public const string Hydro = "Element.Hydro";

        /// <summary>火</summary>
        public const string Pyro = "Element.Pyro";

        /// <summary>冰</summary>
        public const string Cryo = "Element.Cryo";
    }

    /// <summary>武器类型筛选名称。</summary>
    public static class WeaponType
    {
        /// <summary>单手剑</summary>
        public const string Sword = "WeaponType.Sword";

        /// <summary>双手剑</summary>
        public const string Claymore = "WeaponType.Claymore";

        /// <summary>长柄武器</summary>
        public const string Polearm = "WeaponType.Polearm";

        /// <summary>法器</summary>
        public const string Catalyst = "WeaponType.Catalyst";

        /// <summary>弓</summary>
        public const string Bow = "WeaponType.Bow";
    }

    /// <summary>角色界面与养成识别文案。</summary>
    public static class Character
    {
        /// <summary>属性</summary>
        public const string AttributeTab = "Character.AttributeTab";

        /// <summary>武器</summary>
        public const string WeaponTab = "Character.WeaponTab";

        /// <summary>天赋</summary>
        public const string TalentTab = "Character.TalentTab";

        /// <summary>普通攻击</summary>
        public const string NormalAttack = "Character.NormalAttack";

        /// <summary>元素战技</summary>
        public const string ElementalSkill = "Character.ElementalSkill";

        /// <summary>元素爆发</summary>
        public const string ElementalBurst = "Character.ElementalBurst";

        /// <summary>天赋介绍</summary>
        public const string TalentDescription = "Character.TalentDescription";

        /// <summary>天赋等级+3 匹配正则</summary>
        public const string TalentLevelBonusRegex = "Character.TalentLevelBonusRegex";
    }

    /// <summary>战斗元素反应 OCR 关键词。</summary>
    public static class Combat
    {
        /// <summary>免疫</summary>
        public const string ReactionImmune = "Combat.ReactionImmune";

        /// <summary>蒸发</summary>
        public const string ReactionVaporize = "Combat.ReactionVaporize";

        /// <summary>感电</summary>
        public const string ReactionElectroCharged = "Combat.ReactionElectroCharged";

        /// <summary>结晶</summary>
        public const string ReactionCrystallize = "Combat.ReactionCrystallize";

        /// <summary>扩散</summary>
        public const string ReactionSwirl = "Combat.ReactionSwirl";

        /// <summary>绽放</summary>
        public const string ReactionBloom = "Combat.ReactionBloom";

        /// <summary>冻结</summary>
        public const string ReactionFrozen = "Combat.ReactionFrozen";

        /// <summary>超载</summary>
        public const string ReactionOverloaded = "Combat.ReactionOverloaded";

        /// <summary>融化</summary>
        public const string ReactionMelt = "Combat.ReactionMelt";

        /// <summary>燃烧</summary>
        public const string ReactionBurning = "Combat.ReactionBurning";

        /// <summary>超导</summary>
        public const string ReactionSuperconduct = "Combat.ReactionSuperconduct";

        /// <summary>激化</summary>
        public const string ReactionQuicken = "Combat.ReactionQuicken";
    }

    /// <summary>冒险之证提升指南与培养计划文案。</summary>
    public static class TrainingGuide
    {
        /// <summary>秘境</summary>
        public const string DomainTab = "TrainingGuide.DomainTab";

        /// <summary>提升指南</summary>
        public const string GuideTab = "TrainingGuide.GuideTab";

        /// <summary>当前暂无可获取的培养素材</summary>
        public const string NoTargets = "TrainingGuide.NoTargets";

        /// <summary>暂无</summary>
        public const string EmptyNone = "TrainingGuide.EmptyNone";

        /// <summary>没有</summary>
        public const string EmptyNo = "TrainingGuide.EmptyNo";

        /// <summary>已完成</summary>
        public const string EmptyCompleted = "TrainingGuide.EmptyCompleted";

        /// <summary>可能获得奖励</summary>
        public const string PossibleRewards = "TrainingGuide.PossibleRewards";

        /// <summary>需求角色</summary>
        public const string DemandCharacter = "TrainingGuide.DemandCharacter";

        /// <summary>培养需求</summary>
        public const string DemandLabel = "TrainingGuide.DemandLabel";

        /// <summary>当前拥有</summary>
        public const string InventoryLabel = "TrainingGuide.InventoryLabel";

        /// <summary>推荐</summary>
        public const string Recommended = "TrainingGuide.Recommended";

        /// <summary>等级</summary>
        public const string Level = "TrainingGuide.Level";

        /// <summary>冒险等阶</summary>
        public const string AdventureRank = "TrainingGuide.AdventureRank";

        /// <summary>解锁</summary>
        public const string Unlock = "TrainingGuide.Unlock";

        /// <summary>探索派遣奖励</summary>
        public const string ExpeditionRewardPrompt = "TrainingGuide.ExpeditionRewardPrompt";

        /// <summary>已售</summary>
        public const string ShopSoldOut = "TrainingGuide.ShopSoldOut";
    }
}
