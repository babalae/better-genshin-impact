using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>一个下载任务。</summary>
/// <param name="Id">任务标识。</param>
/// <param name="Name">名称。</param>
/// <param name="State">状态。</param>
/// <param name="ReceivedBytes">已下载的字节数。</param>
/// <param name="TotalBytes">总字节数，未知时为 null。</param>
/// <param name="BytesPerSecond">速度。</param>
/// <param name="Error">失败原因。</param>
public sealed record DownloadDto(Guid Id, string Name, DownloadState State, long ReceivedBytes, long? TotalBytes, double BytesPerSecond, string? Error);

/// <summary>一块可以清理的磁盘空间。</summary>
/// <param name="Id">标识。</param>
/// <param name="Name">名称。</param>
/// <param name="Group">分组。</param>
/// <param name="Description">存放的内容。</param>
/// <param name="CleanupEffect">清理后的影响。</param>
/// <param name="SizeBytes">占用的字节数。</param>
/// <param name="CanCleanup">现在是否可以清理。</param>
/// <param name="BusyReason">现在不能清理的原因。</param>
/// <param name="RequiresConfirmation">清理前是否需要确认。</param>
/// <param name="IsCleanupPending">是否已安排在下次启动时清理。</param>
public sealed record StorageAreaDto(string Id, string Name, StorageGroup Group, string Description, string CleanupEffect, long SizeBytes,
    bool CanCleanup, string? BusyReason, bool RequiresConfirmation, bool IsCleanupPending);

/// <summary>清理磁盘空间的参数。</summary>
/// <param name="Id">标识。</param>
/// <param name="Confirmed">是否已确认。</param>
public sealed record CleanupStorageRequest([property: Description("标识，取自 storage.list")] string Id,
    [property: Description("清理会丢失数据时，确认后传 true")] bool Confirmed = false);

/// <summary>下载任务和磁盘空间。</summary>
public sealed class StorageOperations(IDownloadMonitor downloads, IStorageService storage) : IExternalOperations
{
    /// <summary>列出下载任务。</summary>
    [ExternalOperation("downloads.list", ExternalAccessLevel.Read, "列出本次启动后的下载任务和进度", Exposure = ExternalExposure.FirstParty)]
    public IReadOnlyList<DownloadDto> ListDownloads() => downloads.Tasks.Select(task =>
    {
        var progress = task.Progress;
        return new DownloadDto(task.Id, task.Request.DisplayName, progress.State, progress.ReceivedBytes, progress.TotalBytes,
            progress.BytesPerSecond, progress.Error);
    }).ToArray();

    /// <summary>列出磁盘空间。</summary>
    [ExternalOperation("storage.list", ExternalAccessLevel.Read, "列出软件各部分占用的磁盘空间；需要统计文件大小，可能较慢", Exposure = ExternalExposure.FirstParty)]
    public async Task<IReadOnlyList<StorageAreaDto>> ListStorageAsync(CancellationToken ct)
    {
        List<StorageAreaDto> result = [];
        foreach (var area in storage.GetAreas())
        {
            var busyReason = area.GetBusyReason?.Invoke();
            result.Add(new StorageAreaDto(area.Id, area.DisplayName, area.Group, area.Description, area.CleanupEffect,
                await storage.MeasureAsync(area, ct).ConfigureAwait(false),
                area.Timing != StorageCleanupTiming.None && string.IsNullOrEmpty(busyReason), busyReason,
                area.RequiresConfirmation, storage.IsCleanupPending(area)));
        }

        return result;
    }

    /// <summary>清理磁盘空间。</summary>
    [ExternalOperation("storage.cleanup", ExternalAccessLevel.Manage, "清理一块磁盘空间；部分空间在下次启动时才清理", Exposure = ExternalExposure.FirstParty)]
    public Task<StorageCleanupResult> CleanupAsync(CleanupStorageRequest request, CancellationToken ct)
    {
        var area = storage.GetAreas().FirstOrDefault(item => item.Id == request.Id)
                   ?? throw new KeyNotFoundException($"没有存储区域 {request.Id}。");
        if (area.RequiresConfirmation && !request.Confirmed)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsConfirm,
                $"清理“{area.DisplayName}”：{area.CleanupEffect}。确认后请带 confirmed=true 重试。");
        }

        return storage.CleanupAsync(area, ct);
    }
}
