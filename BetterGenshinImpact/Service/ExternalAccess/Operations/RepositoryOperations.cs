using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个脚本仓库。</summary>
/// <param name="Id">仓库 ID。</param>
public sealed record RepositoryRequest([property: Description("仓库 ID，取自 repositories.list")] string Id);

/// <summary>一个脚本仓库。</summary>
/// <param name="Id">仓库 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="IsOfficial">是否为官方仓库。</param>
/// <param name="CanSync">是否可以同步；本地仓库不能。</param>
/// <param name="IsSyncing">是否正在由接口同步。</param>
/// <param name="LastError">最近一次由接口同步失败的原因。</param>
public sealed record RepositoryDto(string Id, string Name, bool IsOfficial, bool CanSync, bool IsSyncing, string? LastError);

/// <summary>脚本仓库的查询与同步。</summary>
public sealed class RepositoryOperations(
    PuloniaRepositoryManagementService repositories,
    ExternalDataChanges changes,
    ILogger<RepositoryOperations> logger) : IExternalOperations
{
    /// <summary>由接口发起的同步，键为仓库 ID，值为结果；还没有结束时为 null。</summary>
    private readonly ConcurrentDictionary<string, SyncResult?> _syncs = new();

    /// <summary>列出仓库。</summary>
    [ExternalOperation("repositories.list", ExternalAccessLevel.Read, "列出脚本仓库，以及是否正在同步", Exposure = ExternalExposure.FirstParty)]
    public async Task<IReadOnlyList<RepositoryDto>> ListAsync(CancellationToken ct)
        => (await repositories.Repositories.GetRepositoriesAsync(ct).ConfigureAwait(false)).Select(repository =>
        {
            var isKnown = _syncs.TryGetValue(repository.Id, out var result);
            return new RepositoryDto(repository.Id, repository.Name, repository.IsOfficial, repository.IsRemote,
                isKnown && result is null, result?.Error);
        }).ToArray();

    /// <summary>在后台同步仓库。</summary>
    [ExternalOperation("repositories.sync", ExternalAccessLevel.Control, "从网络同步一个脚本仓库；立即返回，用 repositories.list 查看是否完成",
        Exposure = ExternalExposure.FirstParty, StartsBackgroundWork = true)]
    public async Task SyncAsync(RepositoryRequest request, CancellationToken ct)
    {
        var repository = (await repositories.Repositories.GetRepositoriesAsync(ct).ConfigureAwait(false))
                         .FirstOrDefault(item => item.Id == request.Id) ?? throw new KeyNotFoundException($"没有脚本仓库 {request.Id}。");
        if (!repository.IsRemote)
        {
            throw new InvalidOperationException("本地仓库不能同步。");
        }

        // 已经在同步时不再重复开始
        if (_syncs.TryGetValue(repository.Id, out var running) && running is null)
        {
            return;
        }

        _syncs[repository.Id] = null;
        changes.Mark(ExternalDataKind.Repositories);
        ExternalDispatch.RunInBackground(logger, $"同步脚本仓库 {repository.Name}", async () =>
        {
            string? error = null;
            try
            {
                await repositories.UpdateAsync(repository.Id, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
                throw;
            }
            finally
            {
                _syncs[repository.Id] = new SyncResult(error);
                changes.Mark(ExternalDataKind.Repositories);
            }
        });
    }

    /// <summary>一次同步的结果。</summary>
    /// <param name="Error">失败原因；成功时为 null。</param>
    private sealed record SyncResult(string? Error);
}
