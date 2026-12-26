using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BetterGenshinImpact.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 一条龙配置文件（User\OneDragon\{配置名}.json）的读写。
/// 所有实例共用这个目录，写入使用"临时文件 + 原子替换"，其他实例读取时不会读到写了一半的文件
/// </summary>
public static class OneDragonFlowConfigStore
{
    /// <summary>
    /// 一条龙配置文件所在目录
    /// </summary>
    public static readonly string Folder = Global.Absolute(@"User\OneDragon");

    /// <summary>
    /// 不带 BOM 的 UTF-8，与原来 File.WriteAllText 的默认编码一致
    /// </summary>
    private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);

    /// <summary>
    /// 串行化本进程内的写入，避免任务线程与界面线程同时替换同一个文件
    /// </summary>
    private static readonly object WriteLock = new();

    /// <summary>
    /// 一条龙任务把首领讨伐累计领奖次数写入文件后触发，参数为配置名与新的次数。
    /// 只在写入的进程内触发，可能来自任务线程
    /// </summary>
    public static event Action<string, int>? AutoBossCompletedRunCountSaved;

    /// <summary>配置组引用写入成功后，在重命名的 UI 线程同步通知配置名、旧组名和新组名。</summary>
    internal static event Action<string, string, string>? ScriptGroupReferencesRenamed;

    /// <summary>
    /// 返回配置文件路径
    /// </summary>
    /// <param name="configName">配置名</param>
    /// <returns>配置文件的绝对路径</returns>
    public static string GetFilePath(string configName) => Path.Combine(Folder, $"{configName}.json");

    /// <summary>
    /// 按配置名读取一条龙配置
    /// </summary>
    /// <param name="configName">配置名</param>
    /// <returns>配置；文件不存在时返回 null</returns>
    /// <exception cref="JsonException">配置文件内容无效</exception>
    public static OneDragonFlowConfig? Load(string configName)
    {
        var filePath = GetFilePath(configName);
        if (!File.Exists(filePath))
        {
            return null;
        }

        return JsonConvert.DeserializeObject<OneDragonFlowConfig>(File.ReadAllText(filePath));
    }

    /// <summary>
    /// 把配置原子写入 {配置名}.json
    /// </summary>
    /// <param name="config">要写入的配置</param>
    public static void Write(OneDragonFlowConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var json = JsonConvert.SerializeObject(config, Formatting.Indented);
        lock (WriteLock)
        {
            WriteAtomically(GetFilePath(config.Name), json);
        }
    }

    /// <summary>
    /// 同步配置组改名，单个配置损坏或不可写时继续处理其余文件。
    /// </summary>
    internal static void RenameScriptGroupReferences(string folder, string oldName, string newName,
        Action<string, Exception> onError)
    {
        // 与一条龙执行时的判断一致，同名的内置任务并非配置组。
        if (OneDragonTaskItem.BuiltInTaskNames.Contains(oldName) || !Directory.Exists(folder))
        {
            return;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(folder, "*.json");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            onError(folder, e);
            return;
        }

        foreach (var path in files)
        {
            try
            {
                lock (WriteLock)
                {
                    // 仅修改引用，保留当前版本不认识的配置字段。
                    var config = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(path),
                        new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
                    if (config == null || !RenameTasks(config, oldName, newName))
                    {
                        continue;
                    }
                    WriteAtomically(path, config.ToString(Formatting.Indented));
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                onError(path, e);
                continue;
            }

            // 文件已保存。某个页面的旧缓存失效时，其余页面和文件仍需继续同步。
            var handlers = ScriptGroupReferencesRenamed;
            if (handlers == null)
            {
                continue;
            }
            foreach (Action<string, string, string> notify in handlers.GetInvocationList())
            {
                try
                {
                    notify(Path.GetFileNameWithoutExtension(path), oldName, newName);
                }
                catch (Exception e)
                {
                    onError(path, e);
                }
            }
        }
    }

    /// <summary>
    /// 按 OneDragonTaskItem.CreateListFromConfig 的格式判断规则更新任务引用。
    /// </summary>
    private static bool RenameTasks(JObject config, string oldName, string newName)
    {
        // 新格式以任务 ID 为键，同一配置组可以出现多次。
        if (config["TaskDefinitions"] is JObject { Count: > 0 } definitions)
        {
            return RenameValues(definitions.PropertyValues(), oldName, newName);
        }

        // 旧格式以任务名为键，原位替换以保留没有 TaskOrder 时的执行顺序。
        if (config["TaskEnabledList"] is not JObject enabled || enabled.Property(oldName) is not { } entry)
        {
            return false;
        }
        if (enabled.ContainsKey(newName))
        {
            throw new JsonException($"一条龙配置中已有同名任务：{newName}");
        }

        entry.Replace(new JProperty(newName, entry.Value));
        if (config["TaskOrder"] is JArray order)
        {
            RenameValues(order, oldName, newName);
        }
        if (config["NextTaskId"] is JValue { Value: string next } && next == oldName)
        {
            config["NextTaskId"] = newName;
        }
        return true;
    }

    /// <summary>只替换完整匹配的任务名，保留原有键和位置。</summary>
    private static bool RenameValues(IEnumerable<JToken> values, string oldName, string newName)
    {
        var changed = false;
        foreach (var value in values.OfType<JValue>())
        {
            if (value.Value is string name && name == oldName)
            {
                value.Value = newName;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// 只更新文件中的首领讨伐累计领奖次数，其余字段保持文件中的最新值，
    /// 避免任务运行期间覆盖用户在界面上（或其他实例中）做的修改
    /// </summary>
    /// <param name="configName">配置名</param>
    /// <param name="count">新的累计领奖次数</param>
    public static void SaveAutoBossCompletedRunCount(string configName, int count)
    {
        lock (WriteLock)
        {
            var config = Load(configName);
            if (config is null)
            {
                return;
            }

            config.AutoBossCompletedRunCount = count;
            WriteAtomically(GetFilePath(configName), JsonConvert.SerializeObject(config, Formatting.Indented));
        }

        AutoBossCompletedRunCountSaved?.Invoke(configName, count);
    }

    /// <summary>
    /// 读取文件中的首领讨伐累计领奖次数
    /// </summary>
    /// <param name="configName">配置名</param>
    /// <param name="count">读到的次数</param>
    /// <returns>文件存在且内容有效时返回 true</returns>
    public static bool TryReadAutoBossCompletedRunCount(string configName, out int count)
    {
        count = 0;
        try
        {
            var config = Load(configName);
            if (config is null)
            {
                return false;
            }

            count = config.AutoBossCompletedRunCount;
            return true;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 先写临时文件，再原子替换目标文件
    /// </summary>
    /// <param name="filePath">目标文件</param>
    /// <param name="json">文件内容</param>
    private static void WriteAtomically(string filePath, string json)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, json, Utf8WithoutBom);
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
