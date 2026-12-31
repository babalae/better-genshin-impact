using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>条目现在能不能运行。</summary>
public enum QuickRunAvailability
{
    /// <summary>可以直接运行。</summary>
    Ready,

    /// <summary>没刷新或不开放，确认一次后仍可运行。</summary>
    NeedsConfirm,

    /// <summary>需要先同步脚本仓库。</summary>
    NeedsRepository,

    /// <summary>打开对应页面，不在这里运行。</summary>
    Open,

    /// <summary>不能运行。</summary>
    Unavailable
}

/// <summary>条目的状态。</summary>
/// <param name="Availability">能不能运行。</param>
/// <param name="Text">状态说明，例如“今天开放”“可跑 4/6 条，约 30 个”。</param>
/// <param name="ConfirmText">仍要运行时的确认说明；不需要确认时为 null。</param>
/// <param name="Badge">卡片角标上的几个字，例如“明天”“约 30 个”；没有必要说明时为空字符串。</param>
public sealed record QuickRunStatus(QuickRunAvailability Availability, string Text, string? ConfirmText = null, string Badge = "");

/// <summary>计算条目状态所需的当前情况。</summary>
/// <param name="ServerTime">服务器时间，决定秘境开放日。</param>
/// <param name="Now">当前时刻，决定路线是否刷新。</param>
/// <param name="ServerUtcOffsetMinutes">账号服务器相对 UTC 的分钟偏移。</param>
/// <param name="Completions">所显示账号的路线完成记录。</param>
public sealed record QuickRunStatusContext(DateTimeOffset ServerTime, DateTimeOffset Now, int ServerUtcOffsetMinutes,
    PuloniaRouteCompletionIndex Completions);

/// <summary>根据开放日和路线 CD 计算条目状态；不检查队伍，队伍在点“运行”时处理。</summary>
public static class QuickRunStatusEvaluator
{
    /// <summary>计算状态。</summary>
    /// <param name="item">条目。</param>
    /// <param name="option">将要使用的路线方案；不是路线时为 null。</param>
    /// <param name="ignoresCooldown">没刷新的路线是否也跑。</param>
    /// <param name="index">条目索引。</param>
    /// <param name="context">当前情况。</param>
    /// <returns>状态。</returns>
    public static QuickRunStatus Evaluate(QuickRunItem item, QuickRunRouteOption? option, bool ignoresCooldown,
        QuickRunIndex index, QuickRunStatusContext context)
    {
        if (item.IsRoute) return EvaluateRoute(item, option, ignoresCooldown, index, context);
        return item.Kind switch
        {
            QuickRunItemKind.WeeklyBoss => new QuickRunStatus(QuickRunAvailability.Unavailable, "需要手动挑战"),
            QuickRunItemKind.Boss => item.IsSupported
                ? new QuickRunStatus(QuickRunAvailability.Ready, "可以讨伐")
                : new QuickRunStatus(QuickRunAvailability.Unavailable, "自动首领讨伐还不支持"),
            QuickRunItemKind.LeyLine => new QuickRunStatus(QuickRunAvailability.Ready, "可以挑战"),
            QuickRunItemKind.SoloTask => new QuickRunStatus(QuickRunAvailability.Open, "在独立任务页打开"),
            QuickRunItemKind.Script => new QuickRunStatus(QuickRunAvailability.Ready, string.Empty),
            QuickRunItemKind.Artifact => new QuickRunStatus(QuickRunAvailability.Ready, "每天开放"),
            _ => EvaluateDomain(item, index, context.ServerTime)
        };
    }

    /// <summary>没刷新的路线：没有刷新或一次性已完成，正常运行时会跳过。</summary>
    /// <param name="option">路线方案。</param>
    /// <param name="context">当前情况。</param>
    /// <returns>每条路线的状态，顺序与方案相同。</returns>
    public static IReadOnlyList<(QuickRunRoute Route, PuloniaRouteCooldownStatus Status)> GetRouteStatuses(QuickRunRouteOption option,
        QuickRunStatusContext context) => option.Routes.Select(route =>
    {
        var rule = PuloniaRouteCooldown.ResolveFromFileIdentity(PuloniaRouteCooldown.GetFileIdentity(null, route.Resource), null);
        return (route, PuloniaRouteCooldown.GetStatus(rule, context.Completions.Find(rule.FileIdentity), context.Now, context.ServerUtcOffsetMinutes));
    }).ToArray();

    /// <summary>轮换秘境：不开放时说明今天实际掉什么。</summary>
    private static QuickRunStatus EvaluateDomain(QuickRunItem item, QuickRunIndex index, DateTimeOffset serverTime)
    {
        if (item.DropGroup is not { } group) return new QuickRunStatus(QuickRunAvailability.Ready, "可以挑战");
        if (group.IsOpen(serverTime)) return new QuickRunStatus(QuickRunAvailability.Ready, "今天开放", Badge: "开放");
        var day = group.GetDaysUntilOpen(serverTime) == 1 ? "明天" : "后天";
        // 限时全开由游戏活动决定，进入秘境前无法得知，所以仍允许运行
        return new QuickRunStatus(QuickRunAvailability.NeedsConfirm, day + "开放",
            $"今天这里掉落“{index.FindOpenGroup(group, serverTime)?.Items[^1]}”等，不是你要的材料。秘境限时全开时才需要继续。", day);
    }

    /// <summary>路线：按完成记录统计现在能跑几条、大约多少个。</summary>
    private static QuickRunStatus EvaluateRoute(QuickRunItem item, QuickRunRouteOption? option, bool ignoresCooldown,
        QuickRunIndex index, QuickRunStatusContext context)
    {
        if (option is null)
            return index.HasRepository
                ? new QuickRunStatus(QuickRunAvailability.Unavailable, "没有路线")
                : new QuickRunStatus(QuickRunAvailability.NeedsRepository, "需要先同步脚本仓库");
        var statuses = GetRouteStatuses(option, context);
        var ready = statuses.Where(route => ignoresCooldown || !route.Status.IsSkipped).Select(route => route.Route).ToArray();
        var unit = item.Kind == QuickRunItemKind.Monster ? "只" : "个";
        if (ready.Length > 0)
        {
            var count = QuickRunRouteOption.SumCount(ready) is { } total ? $"约 {total} {unit}" : "";
            var routes = ready.Length == statuses.Count ? $"{ready.Length}" : $"{ready.Length}/{statuses.Count}";
            return new QuickRunStatus(QuickRunAvailability.Ready, $"可跑 {routes} 条" + (count.Length > 0 ? "，" + count : ""),
                Badge: count.Length > 0 ? count : $"{ready.Length} 条");
        }

        var next = statuses.Select(route => route.Status.NextEligibleAt).OfType<DateTimeOffset>().DefaultIfEmpty().Min();
        return new QuickRunStatus(QuickRunAvailability.NeedsConfirm,
            next == default ? "已经全部跑过" : $"{FormatTime(next, context.Now)} 起刷新",
            "材料大多还没刷新，会重新走一遍全部路线。", "未刷新");
    }

    /// <summary>下次刷新时间的简短写法，按本机时区。</summary>
    private static string FormatTime(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.ToLocalTime();
        return (local.Date - now.ToLocalTime().Date).Days switch
        {
            0 => $"今天 {local:HH:mm}",
            1 => $"明天 {local:HH:mm}",
            _ => $"{local:M 月 d 日 HH:mm}"
        };
    }
}
