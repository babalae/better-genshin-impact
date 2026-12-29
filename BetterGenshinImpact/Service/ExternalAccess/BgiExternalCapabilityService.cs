using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Models;
using BetterGenshinImpact.Service.Instance;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 提供可由多种外部传输协议复用的 BetterGI 基础能力。
/// </summary>
public sealed class BgiExternalCapabilityService(InstanceService instanceService, BgiQuickRunCapability quickRunCapability) : IBgiExternalCapabilityService
{
    /// <inheritdoc />
    public Task<BgiHealthDto> GetHealthAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = instanceService.Context;
        var uptime = DateTimeOffset.UtcNow - context.StartedAt;
        return Task.FromResult(new BgiHealthDto
        {
            Status = "healthy",
            InstanceRole = context.InstanceType.ToString(),
            ProcessId = context.ProcessId,
            StartedAtUtc = context.StartedAt.ToUniversalTime(),
            UptimeSeconds = Math.Max(0, (long)uptime.TotalSeconds)
        });
    }

    /// <inheritdoc />
    public Task<BgiVersionDto> GetVersionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new BgiVersionDto
        {
            Product = "BetterGI",
            Version = Global.Version,
            ApiVersion = "v1"
        });
    }

    /// <inheritdoc />
    public Task<BgiQuickRunSearchResultDto> SearchQuickRunItemsAsync(string? query, string? category, int limit,
        CancellationToken cancellationToken)
        => quickRunCapability.SearchAsync(query, category, limit, cancellationToken);

    /// <inheritdoc />
    public Task<BgiQuickRunStartResultDto> StartQuickRunAsync(BgiQuickRunStartRequest request, CancellationToken cancellationToken)
        => quickRunCapability.StartAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task<BgiQuickRunRunDto> WaitForQuickRunAsync(string runId, int timeoutSeconds, CancellationToken cancellationToken)
        => quickRunCapability.WaitForRunAsync(runId, timeoutSeconds, cancellationToken);

    /// <inheritdoc />
    public Task<BgiQuickRunTeamsDto> GetQuickRunTeamsAsync(CancellationToken cancellationToken)
        => quickRunCapability.GetTeamsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<BgiQuickRunTeamsDto> UpdateQuickRunTeamAsync(BgiQuickRunTeamUpdateRequest request, CancellationToken cancellationToken)
        => quickRunCapability.UpdateTeamAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<BgiQuickRunRunDto>> GetActiveQuickRunsAsync(CancellationToken cancellationToken)
        => quickRunCapability.GetActiveRunsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<BgiQuickRunRunDto>> ListQuickRunRunsAsync(int limit, CancellationToken cancellationToken)
        => quickRunCapability.ListRunsAsync(limit, cancellationToken);

    /// <inheritdoc />
    public Task<BgiQuickRunRunDto> GetQuickRunAsync(string runId, CancellationToken cancellationToken)
        => quickRunCapability.GetRunAsync(runId, cancellationToken);

    /// <inheritdoc />
    public Task StopQuickRunAsync(string runId, CancellationToken cancellationToken)
        => quickRunCapability.StopAsync(runId, cancellationToken);
}
