using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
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
    /// 同一目录中的所有实例共用独占文件锁。等待仅限共享冲突，超时或无权限时保留原文件。
    /// </summary>
    internal static FileStream AcquireWriteLock(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, ".write.lock");
        var deadline = Environment.TickCount64 + 2000;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }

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
    public static OneDragonFlowConfig? Load(string configName) => ReadFile(GetFilePath(configName));

    /// <summary>读取指定路径，供写入事务在改名前按旧路径读取。</summary>
    private static OneDragonFlowConfig? ReadFile(string filePath)
    {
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
        using var writeLock = AcquireWriteLock(Folder);
        WriteAtomically(GetFilePath(config.Name), JsonConvert.SerializeObject(config, Formatting.Indented));
    }

    /// <summary>同一把锁覆盖旧文件读取、合并和原子提交。返回 null 拒绝保存，重命名不覆盖已有目标。</summary>
    internal static bool TryUpdate(string folder, string originalName,
        Func<OneDragonFlowConfig?, OneDragonFlowConfig?> prepare)
    {
        using var writeLock = AcquireWriteLock(folder);
        if (!IsConfigName(originalName))
        {
            return false;
        }
        var original = Path.Combine(folder, $"{originalName}.json");
        var pending = prepare(ReadFile(original));
        if (pending == null || !IsConfigName(pending.Name))
        {
            return false;
        }

        var rename = originalName != pending.Name;
        var destination = Path.Combine(folder, $"{pending.Name}.json");
        var json = JsonConvert.SerializeObject(pending, Formatting.Indented);
        if (rename && File.Exists(original))
        {
            RenameConfigFile(original, destination, _ => json);
        }
        else
        {
            WriteAtomically(destination, json, overwrite: !rename);
        }
        return true;
    }

    /// <summary>调用方持有目录写锁。配置组和一条龙都先准备完整的新内容，再发布新文件并删除旧文件。</summary>
    internal static void RenameConfigFile(string original, string destination, Func<Stream, string> prepare)
    {
        // 发布新文件之前取得旧文件的删除权限，直到删除完成才关闭。
        // 已有读者不允许删除时直接失败，后来的读者也必须共享删除权限。
        using var source = new FileInfo(original).Create(FileMode.Open, FileSystemRights.Read | FileSystemRights.Delete,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.None, null);
        if (File.GetAttributes(original).HasFlag(FileAttributes.ReadOnly))
        {
            throw new UnauthorizedAccessException("原配置文件只读，无法重命名：" + original);
        }
        var json = prepare(source);
        // 目标已存在时在此直接失败，不能进入下方只针对本次新文件的回滚逻辑。
        WriteAtomically(destination, json, overwrite: false);
        try
        {
            File.Delete(original);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 仍持有写锁。撤回本次创建的文件，外部程序已改写的内容则原样保留。
            try
            {
                if (File.ReadAllText(destination) == json)
                {
                    File.Delete(destination);
                }
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                throw new IOException("配置重命名失败，无法撤回新文件：" + destination,
                    new AggregateException(e, rollback));
            }
            throw;
        }
    }

    /// <summary>配置名只能是当前目录内的文件名，不能包含路径。</summary>
    internal static bool IsConfigName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    /// <summary>
    /// 同步配置组改名，单个配置损坏或不可写时继续处理其余文件。
    /// </summary>
    internal static bool RenameScriptGroupReferences(string folder, string oldName, string newName,
        Action<string, Exception> onError, Func<bool>? moveGroup = null)
    {
        var changed = new List<string>();
        using (AcquireWriteLock(folder))
        {
            // 枚举失败时保留原配置组文件。
            var files = Directory.GetFiles(folder, "*.json");
            // 文件移动和引用更新之间，其他实例不能按弹窗缓存添加旧组。
            if (moveGroup != null && !moveGroup())
            {
                return false;
            }
            // 与一条龙执行时的判断一致，同名的内置任务并非配置组。
            if (OneDragonTaskItem.BuiltInTaskNames.Contains(oldName))
            {
                return true;
            }
            // 短暂的共享冲突放回本批末尾，重读后再试。整批共用等待上限，不跨越目录写锁重放旧名称。
            var pending = new Queue<string>(files);
            var retryUntil = Environment.TickCount64 + 200;
            while (pending.TryDequeue(out var path))
            {
                try
                {
                    // 仅修改引用，保留当前版本不认识的配置字段。
                    var config = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(path),
                        new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
                    if (config == null || !RenameTasks(config, oldName, newName))
                    {
                        continue;
                    }
                    WriteAtomically(path, config.ToString(Formatting.Indented));
                    changed.Add(path);
                }
                catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 && Environment.TickCount64 < retryUntil)
                {
                    pending.Enqueue(path);
                    Thread.Sleep(20);
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                {
                    onError(path, e);
                }
            }
        }

        // 释放独占锁再通知，允许订阅者再次保存。
        foreach (var path in changed)
        {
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
        return true;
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
        using (AcquireWriteLock(Folder))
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
    /// <param name="overwrite">改名时禁止覆盖同名配置。</param>
    private static void WriteAtomically(string filePath, string json, bool overwrite = true)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, json, Utf8WithoutBom);
            File.Move(tempPath, filePath, overwrite);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
