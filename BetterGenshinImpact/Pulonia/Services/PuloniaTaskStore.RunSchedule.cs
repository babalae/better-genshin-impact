using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>主程序的运行调度状态 <c>User/Pulonia/schedule.json</c>。</summary>
public sealed partial class PuloniaTaskStore
{
    /// <summary>运行调度状态的文件名。</summary>
    internal const string RunScheduleFileName = "schedule.json";

    /// <summary>运行调度状态的完整路径。</summary>
    internal string RunSchedulePath => Path.Combine(RootDirectory, RunScheduleFileName);

    /// <summary>
    /// 读取运行调度状态。正式文件损坏时用备份。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>状态，还没有保存过或都读不出时为 null；读取有问题时的说明，正常时为 null</returns>
    public async Task<(PuloniaRunScheduleState? State, string? Problem)> LoadRunScheduleAsync(CancellationToken ct = default)
    {
        string? problem = null;
        foreach (var path in new[] { RunSchedulePath, RunSchedulePath + ".bak" })
        {
            try
            {
                if (await ReadIfExistsAsync(path, ct).ConfigureAwait(false) is { } json)
                    return (ReadRunSchedule(json), problem);
            }
            catch (Exception ex) when (ex is JsonException or PuloniaTaskValidationException or IOException or UnauthorizedAccessException)
            {
                problem ??= ex.Message;
            }
        }
        return (null, problem);
    }

    /// <summary>保存运行调度状态，上一版保留为备份。只由主程序写入，由调用方保证先后顺序。</summary>
    /// <param name="json">序列化后的状态</param>
    /// <param name="ct">取消令牌</param>
    public Task SaveRunScheduleAsync(string json, CancellationToken ct = default) => WriteAtomicallyAsync(RunSchedulePath, json, ct);

    /// <summary>读取并校验运行调度状态。</summary>
    private static PuloniaRunScheduleState ReadRunSchedule(string json)
    {
        var state = PuloniaTaskJson.Read<PuloniaRunScheduleState>(json);
        if (state.SchemaVersion != PuloniaRunScheduleState.CurrentSchemaVersion)
            throw new PuloniaTaskValidationException(RunScheduleFileName, $"不支持格式版本 {state.SchemaVersion}。");
        if (state.Triggers.GroupBy(item => (item.PlanId, item.TriggerId)).Any(group => group.Count() > 1))
            throw new PuloniaTaskValidationException(RunScheduleFileName, "触发器进度重复。");
        foreach (var run in state.Groups.SelectMany(group => group.Runs))
        {
            PuloniaTaskValidator.ValidateId(run.RunId, RunScheduleFileName);
            PuloniaTaskValidator.ValidateId(run.AccountId, RunScheduleFileName);
        }
        return state;
    }
}
