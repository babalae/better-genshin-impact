using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.ExternalAccess.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个实例。</summary>
/// <param name="Id">实例 ID。</param>
public sealed record InstanceRequest([property: Description("实例 ID，取自 instances.list")] string Id);

/// <summary>新建实例的参数。</summary>
/// <param name="Name">实例名。</param>
public sealed record CreateInstanceRequest([property: Description("云原神实例名，1～32 个字符")] string Name);

/// <summary>删除实例的参数。</summary>
/// <param name="Id">实例 ID。</param>
/// <param name="Confirmed">是否已确认。</param>
public sealed record DeleteInstanceRequest([property: Description("实例 ID")] string Id,
    [property: Description("删除会丢失登录状态，确认后传 true")] bool Confirmed = false);

/// <summary>查询日志的参数。</summary>
/// <param name="MinimumLevel">最低级别。</param>
/// <param name="Limit">最多返回的条数。</param>
/// <param name="InstanceId">实例 ID。</param>
public sealed record ListLogsRequest(
    [property: Description("最低级别：Debug、Information、Warning、Error，默认 Information")] string? MinimumLevel = null,
    [property: Description("最多返回最近多少条，默认 200；每个实例最多保留 200 条")] int Limit = 200,
    [property: Description("只返回这个实例的日志，取自 instances.list；不填则包括全部实例")] string? InstanceId = null);

/// <summary>实例发现与管理、全部实例的日志，只在主实例提供。</summary>
public sealed class ExternalInstanceOperations(ExternalInstanceManager instances, ExternalLogHub logs) : IExternalOperations
{
    /// <summary>列出全部已知实例。</summary>
    [ExternalOperation("instances.list", ExternalAccessLevel.Read, "列出全部已知实例，包括没有启动的；状态为 ready 时 baseUrl 是该实例自己的接口地址",
        Scope = ExternalInstanceScope.PrimaryOnly)]
    public Task<IReadOnlyList<ExternalInstanceDto>> ListAsync(CancellationToken ct) => instances.ListAsync(ct);

    /// <summary>取得一个实例。</summary>
    [ExternalOperation("instances.get", ExternalAccessLevel.Read, "取得一个实例的状态和接口地址，可用于等待启动完成", Scope = ExternalInstanceScope.PrimaryOnly)]
    public Task<ExternalInstanceDto> GetAsync(InstanceRequest request, CancellationToken ct) => instances.GetAsync(request.Id, ct);

    /// <summary>新建云原神实例。</summary>
    [ExternalOperation("instances.create", ExternalAccessLevel.Manage, "新建云原神实例，不会自动启动", Scope = ExternalInstanceScope.PrimaryOnly)]
    public Task<ExternalInstanceDto> CreateAsync(CreateInstanceRequest request, CancellationToken ct) => instances.CreateAsync(request.Name, ct);

    /// <summary>启动实例。</summary>
    [ExternalOperation("instances.start", ExternalAccessLevel.Control, "启动云原神实例或桌面分身；立即返回，用 instances.get 等待状态变为 ready",
        Scope = ExternalInstanceScope.PrimaryOnly, StartsBackgroundWork = true)]
    public Task<ExternalInstanceDto> StartAsync(InstanceRequest request, CancellationToken ct) => instances.StartAsync(request.Id, ct);

    /// <summary>清理没有就绪接口的实例。</summary>
    [ExternalOperation("instances.stop", ExternalAccessLevel.Control, "清理启动失败或失去联系的实例；状态为 ready 的实例请直接调用它自己的 system.shutdown",
        Scope = ExternalInstanceScope.PrimaryOnly, StartsBackgroundWork = true)]
    public Task<ExternalInstanceDto> StopAsync(InstanceRequest request, CancellationToken ct) => instances.StopAsync(request.Id, ct);

    /// <summary>删除云原神实例。</summary>
    [ExternalOperation("instances.delete", ExternalAccessLevel.Manage, "删除已停止的云原神实例，登录状态会一并删除且不能恢复", Scope = ExternalInstanceScope.PrimaryOnly)]
    public Task DeleteAsync(DeleteInstanceRequest request, CancellationToken ct) => instances.DeleteAsync(request.Id, request.Confirmed, ct);

    /// <summary>查询最近的日志。</summary>
    [ExternalOperation("logs.list", ExternalAccessLevel.Read, "查询主实例和正在运行的子实例最近的日志，按时间从旧到新", Scope = ExternalInstanceScope.PrimaryOnly)]
    public IReadOnlyList<ExternalLogEvent> ListLogs(ListLogsRequest request)
    {
        if (!ExternalLogWebSocketHandler.TryParseMinimumLevel(request.MinimumLevel, out var minimumLevel))
        {
            throw new ArgumentException("minimumLevel 不是有效的日志级别。");
        }

        return logs.GetRecent(new ExternalLogFilter(minimumLevel, request.InstanceId)).TakeLast(request.Limit).ToArray();
    }
}
