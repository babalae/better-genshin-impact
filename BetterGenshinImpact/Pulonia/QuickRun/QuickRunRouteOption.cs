using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BetterGenshinImpact.Core.Script.Repositories;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>一条路线。</summary>
/// <param name="Name">文件名，不含扩展名。</param>
/// <param name="Resource">仓库中的路线文件。</param>
/// <param name="Count">作者在文件名中写的数量；没有写时为 null。</param>
/// <param name="Needs">按仓库标签判断的队伍要求。</param>
public sealed record QuickRunRoute(string Name, ScriptResourceReference Resource, int? Count, QuickRunNeeds Needs);

/// <summary>
/// 一套路线方案：一个目录中的全部路线。同一种材料的多个方案由不同作者制作，互相替代，一次只跑一套。
/// </summary>
/// <param name="name">方案名称，用于选择。</param>
/// <param name="directory">方案目录。</param>
/// <param name="isRecursive">是否包含子目录。</param>
/// <param name="routes">目录中的路线，按文件名排列。</param>
public sealed partial class QuickRunRouteOption(string name, ScriptResourceReference directory, bool isRecursive,
    IReadOnlyList<QuickRunRoute> routes)
{
    /// <summary>方案名称。</summary>
    public string Name { get; } = name;

    /// <summary>方案目录。</summary>
    public ScriptResourceReference Directory { get; } = directory;

    /// <summary>是否包含子目录。</summary>
    public bool IsRecursive { get; } = isRecursive;

    /// <summary>方案中的路线。</summary>
    public IReadOnlyList<QuickRunRoute> Routes { get; } = routes;

    /// <summary>保存用户选择时使用的稳定标识：仓库 ID 加目录。</summary>
    public string Key => Directory.ScopeKey;

    /// <summary>按标签判断的队伍要求，任一路线需要就算需要。</summary>
    public QuickRunNeeds Needs { get; } = routes.Aggregate(QuickRunNeeds.None, (needs, route) => needs | route.Needs);

    /// <summary>估算总数；任一路线没有写数量时为 null，不给出偏小的数字。</summary>
    public int? Count => SumCount(Routes);

    /// <summary>合计路线数量。</summary>
    /// <param name="routes">要合计的路线。</param>
    /// <returns>合计；没有路线或任一路线没有写数量时为 null。</returns>
    public static int? SumCount(IReadOnlyCollection<QuickRunRoute> routes)
        => routes.Count == 0 || routes.Any(route => route.Count is null) ? null : routes.Sum(route => route.Count!.Value);

    /// <summary>
    /// 从文件名读取作者写的数量，例如“04-幽光星星-新枫丹科学院-15个”“债务处理人-赤王陵左上（3）”“孑遗的留迹x2”。
    /// 一条路线顺带采多种材料时（“7个+霓裳花4x2个”）第一个数量属于目录对应的材料。
    /// </summary>
    /// <param name="fileName">文件名，不含扩展名。</param>
    /// <returns>数量；没有写时为 null。</returns>
    internal static int? ReadCount(string fileName)
        => CountRegex().Match(fileName) is { Success: true } match && int.TryParse(
            match.Groups.Values.Skip(1).First(group => group.Success).Value, out var count) ? count : null;

    /// <summary>依次匹配“15个”“（3）”和结尾的“x2”。</summary>
    [GeneratedRegex(@"(\d{1,4})\s*[个只朵株颗块枚]|[（(]\s*(\d{1,3})\s*[)）]|[xX×](\d{1,3})$")]
    private static partial Regex CountRegex();
}
