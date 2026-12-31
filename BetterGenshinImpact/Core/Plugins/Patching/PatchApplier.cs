using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BetterGenshinImpact.Core.Plugins.Hosting;
using HarmonyLib;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Patching;

/// <summary>
/// 加载单个补丁插件的程序集，应用或撤销它的补丁。
/// 主程序中只有这里调用 Harmony：没有启用补丁插件时不会执行到这里，也就不会加载 Harmony。
/// </summary>
internal static class PatchApplier
{
    /// <summary>
    /// 每个插件使用独立的 Harmony 标识，前缀后接插件标识。
    /// </summary>
    private const string HarmonyIdPrefix = "plugin:";

    /// <summary>
    /// 加载插件程序集并应用它的全部补丁。任何一步失败都撤销该插件的全部补丁，原因写入结果，不抛出异常。
    /// </summary>
    /// <param name="manifest">插件清单。</param>
    /// <param name="directory">插件目录。</param>
    /// <param name="hostAssemblies">判断主程序能否提供某个程序集。</param>
    /// <param name="pluginLogger">插件自己的日志。</param>
    /// <param name="logger">主程序的日志。</param>
    public static PatchPluginLoad Apply(PluginManifest manifest, string directory, HostAssemblyResolver hostAssemblies,
        ILogger pluginLogger, ILogger logger)
    {
        var load = new PatchPluginLoad(manifest, directory, new PluginContext(manifest, directory, pluginLogger));
        try
        {
            // 1. 加载程序集，规则与普通插件相同
            var entryPath = Path.GetFullPath(Path.Combine(directory, manifest.Entry));
            load.LoadContext = new PluginLoadContext(manifest.Id, entryPath, hostAssemblies);
            load.Assembly = load.LoadContext.LoadFromAssemblyPath(entryPath);
            var types = load.Assembly.GetTypes();

            // 2. 可选入口：让插件准备补丁要用的数据，或手动打补丁
            var harmony = new Harmony(HarmonyIdPrefix + manifest.Id);
            CreateEntry(types)?.OnPatching(load.Context, harmony);

            // 3. 应用 [HarmonyPatch] 补丁类
            foreach (var type in types)
            {
                ApplyClass(harmony, type);
            }
        }
        catch (Exception e)
        {
            load.Error = DescribeError(e);
            logger.LogError(e, "加载补丁插件 {Id} {Version} 失败，撤销它的全部补丁", manifest.Id, manifest.Version);
            Rollback(load, logger);
        }

        return load;
    }

    /// <summary>
    /// 撤销插件的全部补丁。
    /// </summary>
    public static void Rollback(PatchPluginLoad load, ILogger logger)
    {
        load.PatchedMethods = [];
        try
        {
            var id = HarmonyIdPrefix + load.Manifest.Id;
            new Harmony(id).UnpatchAll(id);
        }
        catch (Exception e)
        {
            logger.LogError(e, "撤销补丁插件 {Id} 的补丁失败，重启后恢复", load.Manifest.Id);
        }
    }

    /// <summary>
    /// 全部插件处理完后，重新生成一遍被修改的方法，让互相调用的方法上的补丁都生效。
    /// Harmony 生成的替换方法会立即按完全优化编译，当时还没有补丁的小方法可能被内联进去，之后再给小方法打补丁，在这里就不生效。
    /// 打过补丁的方法不会再被内联，因此此时重新生成即可。
    /// </summary>
    public static void RegeneratePatchedMethods(ILogger logger)
    {
        var methods = Harmony.GetAllPatchedMethods().ToList();
        if (methods.Count < 2)
        {
            return;
        }

        // 不添加新的补丁，只按已有的补丁重新生成
        var harmony = new Harmony(HarmonyIdPrefix);
        foreach (var method in methods)
        {
            try
            {
                harmony.Patch(method);
            }
            catch (Exception e)
            {
                // 原来的替换方法仍然有效
                logger.LogWarning(e, "重新生成方法 {Method} 失败，它调用的其他被修改的方法可能不生效", GetDisplayName(method));
            }
        }
    }

    /// <summary>
    /// 全部插件处理完后，填写每个插件修改的方法，以及同时修改这些方法的其他插件。
    /// </summary>
    public static void CollectPatchedMethods(IReadOnlyList<PatchPluginLoad> loads)
    {
        var methods = loads.ToDictionary(l => l.Manifest.Id, _ => new List<PatchedMethod>(), StringComparer.Ordinal);
        foreach (var method in Harmony.GetAllPatchedMethods())
        {
            var owners = (Harmony.GetPatchInfo(method)?.Owners ?? Enumerable.Empty<string>())
                .Where(owner => owner.StartsWith(HarmonyIdPrefix, StringComparison.Ordinal))
                .Select(owner => owner[HarmonyIdPrefix.Length..])
                .Where(methods.ContainsKey)
                .ToList();
            foreach (var owner in owners)
            {
                methods[owner].Add(new PatchedMethod(GetDisplayName(method), owners.Where(o => o != owner).ToList()));
            }
        }

        foreach (var load in loads)
        {
            load.PatchedMethods = methods[load.Manifest.Id].OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// 创建插件的 <see cref="IPatchPlugin"/> 入口，没有实现时返回 null。
    /// </summary>
    /// <exception cref="InvalidOperationException">实现了多个入口。</exception>
    private static IPatchPlugin? CreateEntry(Type[] types)
    {
        var entries = types.Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IPatchPlugin).IsAssignableFrom(t)).ToList();
        return entries.Count switch
        {
            0 => null,
            1 => (IPatchPlugin)Activator.CreateInstance(entries[0], nonPublic: true)!,
            _ => throw new InvalidOperationException($"插件只能有一个 {nameof(IPatchPlugin)} 实现，当前为 {entries.Count} 个。"),
        };
    }

    /// <summary>
    /// 应用一个补丁类。没有 Harmony 特性的类不处理；带 [HarmonyPatchCategory] 的类留给插件在入口中按需应用。
    /// </summary>
    private static void ApplyClass(Harmony harmony, Type type)
    {
        if (!type.IsDefined(typeof(HarmonyPatch), inherit: false) || type.IsDefined(typeof(HarmonyPatchCategory), inherit: false))
        {
            return;
        }

        try
        {
            harmony.CreateClassProcessor(type).Patch();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"补丁类 {type.Name}{DescribeTarget(type)}：{e.GetBaseException().Message}", e);
        }
    }

    /// <summary>
    /// 补丁类用特性声明的目标方法。Harmony 找不到目标时，错误信息中没有目标的名称，需要另外补上。
    /// </summary>
    private static string DescribeTarget(Type patchClass)
    {
        var target = HarmonyMethodExtensions.GetMergedFromType(patchClass);
        return target.methodName is { Length: > 0 } name
            ? $"（目标 {target.declaringType?.Name}.{name}）"
            : string.Empty;
    }

    /// <summary>
    /// 取界面显示的失败原因。
    /// </summary>
    private static string DescribeError(Exception e) => e switch
    {
        // 补丁类的异常已经带上类名和根本原因
        InvalidOperationException { InnerException: not null } => e.Message,
        // 类型无法加载时，具体原因在 LoaderExceptions 中
        ReflectionTypeLoadException { LoaderExceptions: [{ } first, ..] } => first.Message,
        _ => e.GetBaseException().Message,
    };

    /// <summary>
    /// 方法的显示名称。异步方法和迭代器实际修改的是编译器生成的 MoveNext，显示为原来的方法名。
    /// </summary>
    private static string GetDisplayName(MethodBase method)
    {
        var type = method.DeclaringType;
        if (type is { DeclaringType: { } outer } && type.Name.StartsWith('<') && type.Name.IndexOf('>') is > 1 and var end)
        {
            return $"{outer.Name}.{type.Name[1..end]}";
        }

        return type is null ? method.Name : $"{type.Name}.{method.Name}";
    }
}
