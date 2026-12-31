namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>快速运行条目的种类，决定用什么任务执行，以及在分类和搜索结果中的顺序。</summary>
public enum QuickRunItemKind
{
    /// <summary>天赋书：自动秘境。</summary>
    Talent,

    /// <summary>武器秘境材料：自动秘境。</summary>
    WeaponMaterial,

    /// <summary>圣遗物：自动秘境。</summary>
    Artifact,

    /// <summary>首领材料：自动首领讨伐。</summary>
    Boss,

    /// <summary>经验书和摩拉：自动地脉花。</summary>
    LeyLine,

    /// <summary>地方特产：采集路线。</summary>
    Specialty,

    /// <summary>怪物掉落：打怪路线。</summary>
    Monster,

    /// <summary>矿物：采集路线。</summary>
    Mineral,

    /// <summary>食材与炼金材料：采集路线。</summary>
    Food,

    /// <summary>周本材料：只说明来源，不能自动执行。</summary>
    WeeklyBoss,

    /// <summary>JS 脚本。</summary>
    Script,

    /// <summary>独立任务：打开独立任务页。</summary>
    SoloTask
}
