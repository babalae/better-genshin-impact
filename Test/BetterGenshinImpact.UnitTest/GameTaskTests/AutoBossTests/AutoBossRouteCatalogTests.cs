using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BetterGenshinImpact.GameTask.AutoBoss;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoBossTests;

/// <summary>
/// 首领路线清单的结构与资源一致性校验。
/// 这里只做纯文件/JSON 校验，不触发 WPF、TaskContext 等运行时初始化。
/// </summary>
public class AutoBossRouteCatalogTests
{
    /// <summary>AutoBoss 资源根目录（测试输出目录下的拷贝）。</summary>
    private static readonly string AssetRoot = Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoBoss", "Assets");

    /// <summary>路线清单文件路径。</summary>
    private static readonly string ManifestPath = Path.Combine(AssetRoot, "AutoBossRoutes.json");

    /// <summary>按清单顺序排列的 8 个国家分组。</summary>
    private static readonly (string Country, string[] Bosses)[] ExpectedCountries =
    [
        ("蒙德", ["急冻树", "无相之雷", "守望者·堕天"]),
        ("璃月", ["爆炎树", "纯水精灵", "古岩龙蜥", "无相之岩", "遗迹巨蛇", "隐山猊兽"]),
        ("稻妻", ["无相之火", "恒常机关阵列", "雷音权现", "魔偶剑鬼", "无相之水"]),
        ("须弥", ["掣电树", "半永恒统辖矩阵", "翠翎恐蕈", "风蚀沙虫", "无相之草", "深罪浸礼者", "兆载永劫龙兽"]),
        ("枫丹", ["歌裴莉娅的葬送", "科培琉司的劫罚", "实验性场力发生装置", "魔像督军", "千年珍珠骏麟", "水形幻人", "铁甲熔火帝皇"]),
        ("纳塔", ["金焰绒翼龙暴君", "灵觉隐修的迷者", "秘源机兵·构型械", "秘源机兵·统御械", "熔岩辉龙像", "深邃摹结株", "贪食匿叶龙山王"]),
        ("挪德卡莱", ["蕴光月守宫", "深黯魇语之主", "超重型陆巡舰·机动战垒", "霜夜巡天灵主", "蕴光月幻蝶", "重拳出击鸭"]),
        ("至冬", ["不灭衍生造物", "嵌合翼骏狮", "游雪的护刃", "浪涛锚定者", "嵌合海盘兽"])
    ];

    /// <summary>合法步骤类型。</summary>
    private static readonly string[] ValidStepTypes = ["pathing", "key_mouse"];

    /// <summary>合法重定位策略。</summary>
    private static readonly string[] ValidRepositions = ["last_point", "route", "replay_approach"];

    [Fact]
    public void Manifest_ShouldExistAndParse()
    {
        Assert.True(File.Exists(ManifestPath), $"未找到路线清单：{ManifestPath}");

        var bosses = ReadManifest();
        Assert.Equal(46, bosses.Count);
    }

    [Fact]
    public void Manifest_ShouldKeepCountryGroupingAndOrder()
    {
        var bosses = ReadManifest();

        var actual = bosses
            .GroupBy(boss => boss.GetProperty("country").GetString()!)
            .Select(group => (Country: group.Key, Bosses: group.Select(boss => boss.GetProperty("name").GetString()!).ToArray()))
            .ToArray();

        Assert.Equal(ExpectedCountries.Length, actual.Length);
        for (var i = 0; i < ExpectedCountries.Length; i++)
        {
            Assert.Equal(ExpectedCountries[i].Country, actual[i].Country);
            Assert.Equal(ExpectedCountries[i].Bosses, actual[i].Bosses);
        }
    }

    /// <summary>
    /// 校验每种重定位策略至少有一个 Boss 使用。
    /// </summary>
    [Fact]
    public void Manifest_ShouldCoverEveryRepositionStrategy()
    {
        var bosses = ReadManifest();

        foreach (var reposition in ValidRepositions)
        {
            Assert.True(
                bosses.Any(RepositionIs(reposition)),
                $"清单中没有任何 Boss 使用 {reposition} 策略，可能导致该分支失去覆盖");
        }
    }

    [Fact]
    public void LastPathingFile_ShouldReturnLastPathingStep()
    {
        var entry = new AutoBossRouteEntry
        {
            Approach =
            [
                new AutoBossStep { Type = AutoBossStepType.Pathing, File = "pathing/normal/a.json" },
                new AutoBossStep { Type = AutoBossStepType.KeyMouse, File = "pathing/km/b.json" },
                new AutoBossStep { Type = AutoBossStepType.Pathing, File = "pathing/normal/c.json" }
            ]
        };

        Assert.Equal("pathing/normal/c.json", entry.LastPathingFile());
    }

    [Fact]
    public void EnumerateRouteFiles_ShouldMatchManifestRoutePaths()
    {
        foreach (var boss in ReadManifest())
        {
            var entry = new AutoBossRouteEntry
            {
                Approach = boss.GetProperty("approach").EnumerateArray()
                    .Select(step => new AutoBossStep
                    {
                        Type = step.GetProperty("type").GetString()!,
                        File = step.GetProperty("file").GetString()!
                    }).ToList(),
                Reposition = boss.GetProperty("reposition").GetString()!,
                RepositionRoute = boss.TryGetProperty("reposition_route", out var route) ? route.GetString()! : string.Empty
            };

            Assert.Equal(RoutePaths(boss).ToArray(), AutoBossRouteCatalog.EnumerateRouteFiles(entry).ToArray());
        }
    }

    [Fact]
    public void Manifest_ShouldReferenceExistingRoutes()
    {
        var missing = new List<string>();
        foreach (var boss in ReadManifest())
        {
            foreach (var route in RoutePaths(boss))
            {
                if (!File.Exists(Path.Combine(AssetRoot, route.Replace('/', Path.DirectorySeparatorChar))))
                {
                    missing.Add($"{NameOf(boss)} -> {route}");
                }
            }
        }

        Assert.True(missing.Count == 0, $"清单引用的路线文件不存在：{string.Join("; ", missing)}");
    }

    /// <summary>
    /// 校验清单自身自洽：步骤非空、类型合法、文件非空；重定位策略合法且 route 策略必须有路线。
    /// </summary>
    [Fact]
    public void Manifest_ShouldBeSelfConsistent()
    {
        var problems = new List<string>();
        foreach (var boss in ReadManifest())
        {
            var name = NameOf(boss);

            var approach = boss.GetProperty("approach");
            if (approach.GetArrayLength() == 0)
            {
                problems.Add($"{name} 的 approach 为空");
            }

            for (var i = 0; i < approach.GetArrayLength(); i++)
            {
                var step = approach[i];
                var type = step.GetProperty("type").GetString() ?? string.Empty;
                var file = step.GetProperty("file").GetString();
                if (!ValidStepTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add($"{name} 第 {i + 1} 步类型非法：{type}");
                }

                if (string.IsNullOrWhiteSpace(file))
                {
                    problems.Add($"{name} 第 {i + 1} 步缺少 file");
                }
            }

            var reposition = boss.GetProperty("reposition").GetString() ?? string.Empty;
            if (!ValidRepositions.Contains(reposition, StringComparer.OrdinalIgnoreCase))
            {
                problems.Add($"{name} 的重定位策略非法：{reposition}");
            }

            if (string.Equals(reposition, "route", StringComparison.OrdinalIgnoreCase)
                && (!boss.TryGetProperty("reposition_route", out var route) || string.IsNullOrWhiteSpace(route.GetString())))
            {
                problems.Add($"{name} 使用 route 策略但缺少 reposition_route");
            }

            if (string.Equals(reposition, "last_point", StringComparison.OrdinalIgnoreCase)
                && !StepTypes(boss).Any(type => string.Equals(type, "pathing", StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add($"{name} 使用 last_point 策略但没有地图追踪步骤");
            }
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact]
    public void AssetRoot_ShouldHaveNoOrphanOrLegacyRoutes()
    {
        var referenced = ReadManifest().SelectMany(RoutePaths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var onDisk = Directory
            .EnumerateFiles(Path.Combine(AssetRoot, "pathing"), "*.json", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(AssetRoot, path).Replace(Path.DirectorySeparatorChar, '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(referenced.Count, onDisk.Count);
        Assert.Empty(onDisk.Except(referenced, StringComparer.OrdinalIgnoreCase));
        Assert.Empty(referenced.Except(onDisk, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void AssetRoot_ShouldNotContainLegacyRouteFileNames()
    {
        var legacyNames = Directory
            .EnumerateFiles(Path.Combine(AssetRoot, "pathing"), "*.json", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => name is not null && (name.EndsWith("前往.json", StringComparison.Ordinal)
                                                || name.EndsWith("强制传送.json", StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(legacyNames!);
    }

    [Fact]
    public void RouteFiles_ShouldBeValidPathingJson()
    {
        foreach (var route in ReadManifest().SelectMany(RoutePaths))
        {
            var path = Path.Combine(AssetRoot, route.Replace('/', Path.DirectorySeparatorChar));
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;

            if (route.Contains("/km/", StringComparison.Ordinal))
            {
                Assert.True(root.TryGetProperty("macroEvents", out _), $"{route} 不是键鼠宏文件");
                continue;
            }

            Assert.True(root.TryGetProperty("positions", out var positions), $"{route} 缺少 positions");
            Assert.Equal(JsonValueKind.Array, positions.ValueKind);
            Assert.True(positions.GetArrayLength() > 0, $"{route} 的 positions 为空");
        }
    }

    /// <summary>
    /// 读取清单中的 Boss 条目数组。
    /// </summary>
    /// <returns>Boss 条目数组。</returns>
    private static List<JsonElement> ReadManifest()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(ManifestPath));
        return document.RootElement.GetProperty("bosses").EnumerateArray().Select(element => element.Clone()).ToList();
    }

    /// <summary>
    /// 取条目名称。
    /// </summary>
    /// <param name="boss">清单条目。</param>
    /// <returns>Boss 名称。</returns>
    private static string NameOf(JsonElement boss)
    {
        return boss.GetProperty("name").GetString()!;
    }

    /// <summary>
    /// 构造判断条目重定位策略的委托。
    /// </summary>
    /// <param name="reposition">策略名。</param>
    /// <returns>判断该条目是否使用指定策略的委托。</returns>
    private static Func<JsonElement, bool> RepositionIs(string reposition)
    {
        return boss => string.Equals(
            boss.GetProperty("reposition").GetString(),
            reposition,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 取条目的前往步骤类型序列。
    /// </summary>
    /// <param name="boss">清单条目。</param>
    /// <returns>步骤类型序列。</returns>
    private static IEnumerable<string> StepTypes(JsonElement boss)
    {
        return boss.GetProperty("approach")
            .EnumerateArray()
            .Select(step => step.GetProperty("type").GetString() ?? string.Empty);
    }

    /// <summary>
    /// 列出条目会用到的全部路线相对路径（前往步骤 + route 重定位路线）。
    /// </summary>
    /// <param name="boss">清单条目。</param>
    /// <returns>路线相对路径序列。</returns>
    private static IEnumerable<string> RoutePaths(JsonElement boss)
    {
        foreach (var step in boss.GetProperty("approach").EnumerateArray())
        {
            var file = step.GetProperty("file").GetString();
            if (!string.IsNullOrWhiteSpace(file))
            {
                yield return file;
            }
        }

        if (boss.TryGetProperty("reposition_route", out var route) && !string.IsNullOrWhiteSpace(route.GetString()))
        {
            yield return route.GetString()!;
        }
    }
}
