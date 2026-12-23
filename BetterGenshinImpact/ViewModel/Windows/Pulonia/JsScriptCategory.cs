namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 添加 JS 脚本窗口的用途分类，按界面上的显示顺序排列。
/// 仓库索引没有可靠的分类字段，由 <see cref="JsScriptClassifier"/> 按名称和标签归类。
/// </summary>
public enum JsScriptCategory
{
    /// <summary>战斗、秘境、锄地。</summary>
    Combat,

    /// <summary>每日、每周的固定事务。</summary>
    Daily,

    /// <summary>采集、钓鱼、伐木、挖矿。</summary>
    Gathering,

    /// <summary>圣遗物与狗粮。</summary>
    Artifact,

    /// <summary>烹饪、锻造、合成。</summary>
    Crafting,

    /// <summary>刷好感。</summary>
    Friendship,

    /// <summary>七圣召唤、千星奇域、演奏等玩法。</summary>
    Minigame,

    /// <summary>切换、统计、设置等辅助工具。</summary>
    Tool,

    /// <summary>无法识别用途。</summary>
    Other
}

/// <summary>
/// 自动生成的脚本封面上的图标。
/// </summary>
public enum JsScriptIcon
{
    /// <summary>剑。</summary>
    Sword,

    /// <summary>秘境入口。</summary>
    Gate,

    /// <summary>星。</summary>
    Star,

    /// <summary>宝石。</summary>
    Gem,

    /// <summary>鱼。</summary>
    Fish,

    /// <summary>树。</summary>
    Tree,

    /// <summary>矿镐。</summary>
    Pick,

    /// <summary>叶子。</summary>
    Leaf,

    /// <summary>房屋。</summary>
    Home,

    /// <summary>购物车。</summary>
    Cart,

    /// <summary>点赞。</summary>
    Like,

    /// <summary>日历。</summary>
    Calendar,

    /// <summary>清单。</summary>
    Clipboard,

    /// <summary>锤子。</summary>
    Hammer,

    /// <summary>锅。</summary>
    Pot,

    /// <summary>爱心。</summary>
    Heart,

    /// <summary>音符。</summary>
    Music,

    /// <summary>卡牌。</summary>
    Cards,

    /// <summary>时钟。</summary>
    Clock,

    /// <summary>切换。</summary>
    Swap,

    /// <summary>图表。</summary>
    Chart,

    /// <summary>调节滑块。</summary>
    Sliders,

    /// <summary>代码。</summary>
    Code
}
