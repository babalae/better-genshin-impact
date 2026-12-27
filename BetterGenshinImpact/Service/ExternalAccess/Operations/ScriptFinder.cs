using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>按种类和路径查找脚本，供浏览、运行和建立计划任务共用。</summary>
public sealed class ScriptFinder(IPuloniaTaskService tasks, PuloniaTaskResourceCatalog catalog)
{
    /// <summary>脚本种类对应的任务定义。</summary>
    public PuloniaTaskDefinition GetDefinition(ScriptType type)
        => tasks.Definitions.First(definition => definition.TaskType == type.ToString().ToLowerInvariant());

    /// <summary>列出一种脚本的全部资源和统一格式的路径。</summary>
    public async Task<IEnumerable<(string Path, PuloniaTaskResourceDescriptor Resource)>> ListAsync(ScriptType type, CancellationToken ct)
        => (await catalog.GetIndexAsync(GetDefinition(type), ct: ct).ConfigureAwait(false)).Resources
            .Select(resource => (Normalize(resource.RelativePath), resource));

    /// <summary>查找一个脚本或目录。</summary>
    /// <exception cref="KeyNotFoundException">没有这个脚本。</exception>
    public async Task<PuloniaTaskResourceDescriptor> FindAsync(ScriptType type, string path, CancellationToken ct)
        => (await ListAsync(type, ct).ConfigureAwait(false))
           .FirstOrDefault(item => string.Equals(item.Path, Normalize(path), StringComparison.OrdinalIgnoreCase)).Resource
           ?? throw new KeyNotFoundException($"没有脚本 {path}。");

    /// <summary>统一路径分隔符；本地目录的根为“.”，与空路径相同。</summary>
    public static string Normalize(string? path)
    {
        var normalized = (path ?? string.Empty).Replace('\\', '/').Trim('/');
        return normalized == "." ? string.Empty : normalized;
    }
}
