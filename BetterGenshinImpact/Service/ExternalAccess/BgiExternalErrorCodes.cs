namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 外部访问能力层与 HTTP 错误响应的稳定机器可读错误码；新增或修改前需要同步更新设计文档与 OpenAPI 描述。
/// </summary>
public static class BgiExternalErrorCodes
{
    /// <summary>请求内容不合法或无法按当前配置执行。</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>缺少或无效的访问令牌。</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>服务内部错误，详细信息记录在 BetterGI 日志中。</summary>
    public const string InternalError = "internal_error";

    /// <summary>请求的资源不存在（未细分的找不到情况）。</summary>
    public const string NotFound = "not_found";

    /// <summary>快速运行条目不存在。</summary>
    public const string ItemNotFound = "item_not_found";

    /// <summary>运行不存在。</summary>
    public const string RunNotFound = "run_not_found";

    /// <summary>计划不存在。</summary>
    public const string PlanNotFound = "plan_not_found";

    /// <summary>触发器不存在。</summary>
    public const string TriggerNotFound = "trigger_not_found";

    /// <summary>快速运行条目当前不能运行。</summary>
    public const string QuickRunUnavailable = "quick_run_unavailable";

    /// <summary>快速运行条目需要确认（confirm=true）才能运行。</summary>
    public const string QuickRunNeedsConfirm = "quick_run_needs_confirm";

    /// <summary>快速运行缺少队伍选择，需要先在 BetterGI 中选好队伍。</summary>
    public const string QuickRunTeamMissing = "quick_run_team_missing";

    /// <summary>还没有可用的脚本仓库。</summary>
    public const string RepositoryMissing = "repository_missing";

    /// <summary>触发器不是热键触发器，不能手动触发。</summary>
    public const string TriggerNotHotkey = "trigger_not_hotkey";

    /// <summary>触发器已停用。</summary>
    public const string TriggerDisabled = "trigger_disabled";
}
