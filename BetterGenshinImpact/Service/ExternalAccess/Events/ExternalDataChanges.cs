using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Events;

/// <summary>会通知变化的数据种类。</summary>
public enum ExternalDataKind
{
    /// <summary>任务计划。</summary>
    Plans,

    /// <summary>账号的增减、名称、顺序和在哪里玩；游戏的状态由 <c>account.changed</c> 通知。</summary>
    Accounts,

    /// <summary>账号或软件的设置，包括实时触发功能的开关。</summary>
    Settings,

    /// <summary>脚本仓库和其中的脚本。</summary>
    Repositories,

    /// <summary>下载任务的增减和状态，不含进度。</summary>
    Downloads,

    /// <summary>插件。</summary>
    Plugins,

    /// <summary>演奏状态和曲目，不含进度。</summary>
    Music
}

/// <summary>事件内容：哪一类数据变了，由调用方重新读取。</summary>
/// <param name="Kind">数据种类。</param>
public sealed record ExternalDataChangedDto(ExternalDataKind Kind);

/// <summary>收集数据变化并发布 <c>data.changed</c>；短时间内的多次变化合并成一条。</summary>
public sealed class ExternalDataChanges(ExternalEventHub events)
{
    /// <summary>合并变化的时间。</summary>
    private static readonly TimeSpan MergeInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>已变化、还没有发布的种类。</summary>
    private readonly ConcurrentDictionary<ExternalDataKind, byte> _pending = new();

    /// <summary>记录一类数据发生了变化，可以在任意线程调用。</summary>
    /// <param name="kind">数据种类。</param>
    public void Mark(ExternalDataKind kind)
    {
        if (_pending.TryAdd(kind, 0))
        {
            _ = PublishLaterAsync(kind);
        }
    }

    /// <summary>等待合并时间后发布；先移除记录再发布，保证之后的变化会再次通知。</summary>
    private async Task PublishLaterAsync(ExternalDataKind kind)
    {
        await Task.Delay(MergeInterval).ConfigureAwait(false);
        _pending.TryRemove(kind, out _);
        events.Publish("data.changed", new ExternalDataChangedDto(kind), permissions: GetPermissions(kind));
    }

    /// <summary>能够读取这类数据的权限，与对应的查询操作一致。</summary>
    private static ExternalPermission GetPermissions(ExternalDataKind kind) => kind switch
    {
        ExternalDataKind.Accounts => ExternalPermission.Basic,
        ExternalDataKind.Plans => ExternalPermission.Tasks | ExternalPermission.Plans,
        ExternalDataKind.Repositories => ExternalPermission.Tasks | ExternalPermission.Software,
        ExternalDataKind.Music => ExternalPermission.Tasks,
        ExternalDataKind.Settings => ExternalPermission.Settings,
        _ => ExternalPermission.Software
    };
}
