using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Http;

/// <summary>一条 HTTP 路由。</summary>
/// <param name="Method">HTTP 方法。</param>
/// <param name="Pattern">相对 <c>/api/v1</c> 的路径，花括号中是请求参数名。</param>
/// <param name="OperationId">对应的操作 ID。</param>
public sealed record ExternalHttpRoute(string Method, string Pattern, string OperationId);

/// <summary>HTTP 地址与操作的对应表；每个操作对应一条路由，由单元测试保证没有遗漏。</summary>
public static class ExternalHttpRoutes
{
    /// <summary>全部路由。</summary>
    public static IReadOnlyList<ExternalHttpRoute> All { get; } =
    [
        // 实例与日志，只有主实例提供
        new("GET", "/instances", "instances.list"),
        new("GET", "/instances/{id}", "instances.get"),
        new("POST", "/instances", "instances.create"),
        new("POST", "/instances/{id}/start", "instances.start"),
        new("POST", "/instances/{id}/stop", "instances.stop"),
        new("DELETE", "/instances/{id}", "instances.delete"),
        new("GET", "/logs", "logs.list"),

        // 状态与运行环境
        new("GET", "/health", "system.health"),
        new("GET", "/version", "system.version"),
        new("GET", "/status", "system.status"),
        new("GET", "/system/update", "system.checkUpdate"),
        new("POST", "/system/shutdown", "system.shutdown"),
        new("POST", "/runtime/start", "runtime.start"),
        new("POST", "/runtime/stop", "runtime.stop"),
        new("POST", "/runtime/close-game", "runtime.closeGame"),
        new("GET", "/runtime/screenshot", "runtime.screenshot"),
        new("POST", "/runtime/activate-window", "runtime.activateWindow"),
        new("POST", "/activity/stop", "activity.stop"),
        new("POST", "/activity/pause", "activity.pause"),
        new("POST", "/activity/resume", "activity.resume"),

        // 看画面和操作键鼠
        new("GET", "/screen/state", "screen.getState"),
        new("GET", "/screen/texts", "screen.readText"),
        new("GET", "/screen/images", "screen.findImage"),
        new("GET", "/screen/templates", "screen.listTemplates"),
        new("PUT", "/screen/templates/{name}", "screen.saveTemplate"),
        new("GET", "/screen/color", "screen.getColor"),
        new("GET", "/screen/color-blocks", "screen.findColor"),
        new("POST", "/input", "input.perform"),

        // 实时触发
        new("GET", "/triggers", "triggers.list"),
        new("PATCH", "/triggers/{id}", "triggers.update"),

        // 快速运行
        new("GET", "/quick-run/items", "quickRun.search"),
        new("POST", "/quick-run/runs", "quickRun.start"),

        // 任务计划与运行
        new("GET", "/plans", "plans.list"),
        new("GET", "/plans/{planId}", "plans.get"),
        new("GET", "/plans/{planId}/preview", "plans.preview"),
        new("GET", "/plan-triggers", "plans.listTriggers"),
        new("PATCH", "/plans/{planId}/triggers/{triggerId}", "plans.updateTrigger"),
        new("POST", "/plans", "plans.create"),
        new("PUT", "/plans/{planId}", "plans.update"),
        new("DELETE", "/plans/{planId}", "plans.delete"),
        new("GET", "/task-types", "taskTypes.list"),
        new("GET", "/task-types/{taskType}", "taskTypes.get"),
        new("POST", "/plan-tasks", "plans.createTask"),
        new("POST", "/runs", "runs.start"),
        new("GET", "/runs", "runs.list"),
        new("GET", "/runs/{runId}", "runs.get"),
        new("POST", "/runs/{runId}/cancel", "runs.cancel"),

        // 独立任务
        new("GET", "/solo-tasks", "soloTasks.list"),
        new("GET", "/solo-tasks/{taskId}", "soloTasks.get"),
        new("POST", "/solo-runs", "soloRuns.start"),
        new("GET", "/solo-runs", "soloRuns.list"),
        new("GET", "/solo-runs/{runId}", "soloRuns.get"),
        new("POST", "/solo-runs/{runId}/stop", "soloRuns.stop"),

        // 账户与库存
        new("GET", "/accounts", "accounts.list"),
        new("GET", "/accounts/{accountId}/route-completions", "accounts.listRouteCompletions"),
        new("DELETE", "/accounts/{accountId}/route-completions", "accounts.clearRouteCompletions"),
        new("GET", "/accounts/{accountId}/inventory", "accounts.getInventory"),

        // 脚本与仓库
        new("GET", "/repositories", "repositories.list"),
        new("POST", "/repositories/{id}/sync", "repositories.sync"),
        new("GET", "/scripts", "scripts.list"),
        new("GET", "/scripts/detail", "scripts.get"),
        new("POST", "/script-runs", "scripts.run"),
        new("GET", "/script-groups", "scriptGroups.list"),
        new("POST", "/script-groups/{name}/run", "scriptGroups.run"),

        // 设置
        new("GET", "/settings", "settings.list"),
        new("GET", "/settings/{section}", "settings.get"),
        new("GET", "/settings/{section}/schema", "settings.describe"),
        new("PATCH", "/settings/{section}", "settings.update"),
        new("GET", "/combat-teams", "combatTeams.get"),
        new("PUT", "/combat-teams", "combatTeams.update"),
        new("GET", "/profiles", "profiles.list"),
        new("PUT", "/profiles/{profileId}", "profiles.save"),
        new("DELETE", "/profiles/{profileId}", "profiles.delete"),

        // 按键宏
        new("GET", "/key-macros", "keyMacros.list"),
        new("GET", "/key-macros/{name}", "keyMacros.get"),
        new("POST", "/key-macros", "keyMacros.create"),
        new("PATCH", "/key-macros/{name}", "keyMacros.update"),
        new("DELETE", "/key-macros/{name}", "keyMacros.delete"),
        new("POST", "/key-macros/{name}/run", "keyMacros.run"),

        // 自动演奏
        new("GET", "/music/scores", "music.listScores"),
        new("GET", "/music/playback", "music.getPlayback"),
        new("POST", "/music/play", "music.play"),
        new("POST", "/music/pause", "music.pause"),
        new("POST", "/music/resume", "music.resume"),
        new("POST", "/music/next", "music.next"),
        new("POST", "/music/previous", "music.previous"),
        new("POST", "/music/stop", "music.stop"),

        // 插件、通知、下载与存储
        new("GET", "/plugins", "plugins.list"),
        new("PATCH", "/plugins/{id}", "plugins.update"),
        new("GET", "/notifications/channels", "notifications.listChannels"),
        new("POST", "/notifications/channels/{id}/test", "notifications.test"),
        new("GET", "/downloads", "downloads.list"),
        new("GET", "/storage", "storage.list"),
        new("POST", "/storage/{id}/cleanup", "storage.cleanup")
    ];
}
