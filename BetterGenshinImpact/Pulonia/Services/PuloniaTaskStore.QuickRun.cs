using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>快速运行记录的读取与保存，复用计划存储的写锁与原子替换。</summary>
public sealed partial class PuloniaTaskStore
{
    /// <summary>快速运行文件名，相对于 User/Pulonia。</summary>
    private const string QuickRunSettingsFileName = "quick-run.json";

    /// <summary>快速运行文件的完整路径。</summary>
    private string QuickRunSettingsPath => Path.Combine(RootDirectory, QuickRunSettingsFileName);

    /// <summary>读取快速运行的记录和设置。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>独立副本；从未保存过时为空内容。</returns>
    public async Task<QuickRunSettings> LoadQuickRunAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadQuickRunAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 在写锁内读取最新内容、修改并保存。每次只改用户刚操作的部分，多个实例同时使用时不会互相覆盖。
    /// </summary>
    /// <param name="update">修改方法，只能修改传入的对象。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>保存后的内容。</returns>
    public async Task<QuickRunSettings> UpdateQuickRunAsync(Action<QuickRunSettings> update, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var writerLock = await AcquireWriterLockAsync(ct).ConfigureAwait(false);
            var settings = await ReadQuickRunAsync(ct).ConfigureAwait(false);
            update(settings);
            TrimQuickRunEntries(settings);
            await WriteAtomicallyAsync(QuickRunSettingsPath, PuloniaTaskJson.Write(settings), ct).ConfigureAwait(false);
            return settings;
        }
        finally { _gate.Release(); }
    }

    /// <summary>读取文件；不存在时返回空内容，格式版本不同时明确报错，不能偷偷丢弃。</summary>
    private async Task<QuickRunSettings> ReadQuickRunAsync(CancellationToken ct)
    {
        if (await ReadIfExistsAsync(QuickRunSettingsPath, ct).ConfigureAwait(false) is not { } json)
            return new QuickRunSettings();
        var settings = PuloniaTaskJson.Read<QuickRunSettings>(json);
        return settings.SchemaVersion == QuickRunSettings.CurrentSchemaVersion
            ? settings
            : throw new InvalidDataException($"不支持快速运行记录的格式版本 {settings.SchemaVersion}。");
    }

    /// <summary>
    /// 超出保留条数的最近运行只去掉运行时间，从首页消失；选过的方案、队伍和设置仍然保留，再次搜到时继续有效。
    /// 没有任何设置的条目直接删除。
    /// </summary>
    private static void TrimQuickRunEntries(QuickRunSettings settings)
    {
        foreach (var entry in settings.Entries.Values.Where(item => item is { IsPinned: false, LastRunAt: not null })
                     .OrderByDescending(item => item.LastRunAt).Skip(QuickRunSettings.MaxRecentCount).ToArray())
            entry.LastRunAt = null;
        foreach (var (key, _) in settings.Entries.Where(item => item.Value is
                     {
                         IsPinned: false, LastRunAt: null, RouteOption: null, Team: null, IgnoresCooldown: false,
                         ProfileId: null, Parameters: null, IsConfirmed: false
                     }).ToArray())
            settings.Entries.Remove(key);
    }
}
