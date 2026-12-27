using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service;

/// <summary>旧调度器配置组的读取与运行，调度器页面、命令行和对外接口共用；不涉及界面。</summary>
/// <param name="scriptService">脚本执行服务。</param>
/// <param name="logger">日志。</param>
public sealed class ScriptGroupRunner(IScriptService scriptService, ILogger<ScriptGroupRunner> logger)
{
    /// <summary>配置组文件所在目录。</summary>
    public static string DirectoryPath { get; } = Global.Absolute(@"User\ScriptGroup");

    /// <summary>配置根，保存“从此执行”的位置。</summary>
    private static AllConfig RootConfig => ConfigService.Config!;

    /// <summary>读取全部配置组，按用户调整的顺序排列。</summary>
    /// <param name="onError">单个文件读取失败时调用；该文件被跳过。</param>
    public List<ScriptGroup> ReadAll(Action<Exception>? onError = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        List<ScriptGroup> groups = [];
        foreach (var file in Directory.GetFiles(DirectoryPath, "*.json"))
        {
            try
            {
                var group = ScriptGroup.FromJson(File.ReadAllText(file));
                SetProjectNextFlagFromSchedule(group);
                if (group.Name == RootConfig.NextScriptGroupName)
                {
                    group.NextFlag = true;
                }

                groups.Add(group);
            }
            catch (Exception e)
            {
                logger.LogDebug(e, "读取单个配置组配置时失败");
                onError?.Invoke(e);
            }
        }

        // 按index排序
        groups.Sort((a, b) => a.Index.CompareTo(b.Index));
        return groups;
    }

    /// <summary>
    /// 在一个独立任务作用域内连续执行选中的配置组。
    /// </summary>
    /// <param name="scriptGroups">要执行的配置组</param>
    /// <param name="loop">是否循环执行</param>
    public async Task RunAsync(List<ScriptGroup> scriptGroups, bool loop = false)
    {
        logger.LogInformation("开始连续执行选中配置组:{Names}", string.Join(",", scriptGroups.Select(x => x.Name)));
        await new TaskRunner().RunThreadAsync(async (runtime, ct) =>
        {
            RunnerContext.Instance.IsContinuousRunGroup = true;
            try
            {
                await RunCoreAsync(runtime, scriptGroups, loop, ct);
            }
            finally
            {
                RunnerContext.Instance.Reset();
            }
        });
    }

    /// <summary>
    /// 复用同一个顶层运行环境与取消令牌执行一次或多次配置组循环。
    /// </summary>
    /// <param name="runtime">所属顶层任务的运行环境</param>
    /// <param name="scriptGroups">要执行的配置组</param>
    /// <param name="loop">是否循环执行</param>
    /// <param name="ct">所属顶层任务的取消令牌</param>
    private async Task RunCoreAsync(GameRuntime runtime, List<ScriptGroup> scriptGroups, bool loop, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var sg = GetNextScriptGroups(scriptGroups);
            foreach (var scriptGroup in sg)
            {
                ct.ThrowIfCancellationRequested();
                await scriptService.RunMulti(runtime, GetNextProjects(scriptGroup), scriptGroup.Name, ct);
                await Task.Delay(2000, ct);
            }

            if (!loop)
            {
                return;
            }
        }
    }

    /// <summary>按“从此执行”的记录标记配置组中的起始任务。</summary>
    private static void SetProjectNextFlagFromSchedule(ScriptGroup group)
    {
        var nst = RootConfig.NextScheduledTask.Find(item => item.Item1 == group.Name);
        foreach (var item in group.Projects)
        {
            item.NextFlag = false;
            if (nst != default)
            {
                if (nst.Item2 == item.Index && nst.Item3 == item.FolderName && nst.Item4 == item.Name)
                {
                    item.NextFlag = true;
                }
            }
        }
    }

    /// <summary>取得要执行的配置组；用户指定过起点时从该组开始，并清除记录。</summary>
    public static List<ScriptGroup> GetNextScriptGroups(List<ScriptGroup> groups)
    {
        if (groups.Where(g => g.NextFlag).Count() > 0)
        {
            List<ScriptGroup> ng = new();
            bool start = false;
            foreach (var group in groups)
            {
                if (group.NextFlag)
                {
                    start = true;
                    group.NextFlag = false;
                    RootConfig.NextScriptGroupName = String.Empty;
                }

                if (start)
                {
                    ng.Add(group);
                }
            }

            return ng;
        }

        return groups;
    }

    /// <summary>取得要执行的任务；用户指定过起点时跳过之前的任务，并清除记录。</summary>
    public static List<ScriptGroupProject> GetNextProjects(ScriptGroup group)
    {
        SetProjectNextFlagFromSchedule(group);
        List<ScriptGroupProject> ls = new List<ScriptGroupProject>();
        if (group.Projects.Where(g => g.NextFlag ?? false).Count() > 0)
        {
            bool start = false;
            foreach (var item in group.Projects)
            {
                if (item.NextFlag ?? false)
                {
                    start = true;
                }

                if (!start)
                {
                    item.SkipFlag = true;
                }
                ls.Add(item);
            }

            if (!start)
            {
                ls.AddRange(group.Projects);
            }

            //拿出来后清空，和置状态
            if (start)
            {
                List<ValueTuple<string, int, string, string>> nextScheduledTask = RootConfig.NextScheduledTask;
                foreach (var item in nextScheduledTask)
                {
                    if (item.Item1 == group.Name)
                    {
                        nextScheduledTask.Remove(item);
                        break;
                    }
                }

                foreach (var item in group.Projects)
                {
                    item.NextFlag = false;
                }
            }

            return ls;
        }

        return group.Projects.Select(g => g).ToList();
    }
}
