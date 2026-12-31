using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>快速运行测试共用的小型仓库索引。</summary>
internal static class QuickRunTestData
{
    /// <summary>测试使用的仓库 ID。</summary>
    public const string RepositoryId = ScriptRepositoryStore.OfficialRepositoryId;

    /// <summary>建立包含特产、怪物、矿物和脚本的索引。</summary>
    public static QuickRunIndex CreateIndex() => new(new QuickRunIndexSource
    {
        Routes =
        [
            // 两位作者的方案；数量多的一套需要纳西妲
            Route("地方特产/枫丹/幽光星星/幽光星星@甲/01-幽光星星-东-15个"),
            Route("地方特产/枫丹/幽光星星/幽光星星@甲/02-幽光星星-西-5个"),
            Route("地方特产/枫丹/幽光星星/有草神@乙/01-幽光星星-东-30个", "纳西妲"),
            // 路线直接放在材料目录，同时还有一套子目录方案
            Route("地方特产/璃月/琉璃袋/01-琉璃袋-3个"),
            Route("地方特产/璃月/琉璃袋/效率版/北/01-琉璃袋"),
            Route("敌人与魔物/原海异种/原海异种@丙/01-原海异种-3只", "战斗"),
            Route("敌人与魔物/飞萤/01-飞萤（4）", "战斗"),
            Route("矿物/水晶块/水晶块@丁/01-水晶块-7个", "挖矿"),
            Route("食材与炼金/甜甜花/01-甜甜花-8个")
        ],
        Scripts =
        [
            Script("NoDescription", "", new DateTime(2025, 1, 1)),
            Script("AutoFish", "自动钓鱼助手~|~到点就钓\n第二行", new DateTime(2026, 1, 1), "钓鱼")
        ],
        ArtifactDomains = [("缘觉塔", ["深林的记忆", "饰金之梦"]), ("新秘境", [])],
        Regions = new Dictionary<string, string> { ["缘觉塔"] = "须弥", ["千年珍珠骏麟"] = "枫丹", ["急冻树"] = "蒙德" },
        SupportedBosses = ["千年珍珠骏麟", "急冻树"],
        CharacterAliases = new Dictionary<string, IReadOnlyList<string>> { ["那维莱特"] = ["水龙", "水龙王"] },
        SoloTasks = [new PuloniaTaskDefinition { TaskType = "solo.auto_fishing", DisplayName = "自动钓鱼" }]
    });

    /// <summary>建立一条路线资源。</summary>
    /// <param name="path">相对 pathing 的路径，不含扩展名。</param>
    /// <param name="tags">仓库标签。</param>
    public static PuloniaTaskResourceDescriptor Route(string path, params string[] tags)
        => new(path[(path.LastIndexOf('/') + 1)..], RepositoryId + "/" + path + ".json", "", "", false, false, 0, default, 0,
            new ScriptResourceReference { RepositoryId = RepositoryId, RelativePath = "pathing/" + path + ".json" }) { Tags = tags };

    /// <summary>建立一个脚本项目。</summary>
    private static PuloniaTaskResourceDescriptor Script(string name, string description, DateTime updatedAt, params string[] tags)
        => new(name, RepositoryId + "/" + name, "", "", true, false, 0, updatedAt, 0,
            new ScriptResourceReference { RepositoryId = RepositoryId, RelativePath = "js/" + name }) { Tags = tags, Description = description };
}
