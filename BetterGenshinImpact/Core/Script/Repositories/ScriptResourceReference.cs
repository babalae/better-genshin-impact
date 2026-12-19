using System;
using BetterGenshinImpact.Helpers;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Core.Script.Repositories;

/// <summary>仓库资源的稳定定位；运行和预览都读取本机仓库的当前内容，不固定版本。</summary>
public sealed class ScriptResourceReference
{
    /// <summary>仓库注册的稳定 ID。</summary>
    [JsonProperty("repository_id", Required = Required.Always)]
    public string RepositoryId { get; init; } = string.Empty;

    /// <summary>相对于仓库 repo/ 内容目录的资源路径。</summary>
    [JsonProperty("relative_path", Required = Required.Always)]
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>参数作用域键，防止同名资源跨仓库共用参数。</summary>
    [JsonIgnore]
    public string ScopeKey => RepositoryId + "/" + RelativePath;

    /// <summary>为同一仓库的子资源建立独立定位。</summary>
    public ScriptResourceReference WithPath(string path) => new()
    {
        RepositoryId = RepositoryId, RelativePath = ScriptRepositorySnapshot.NormalizePath(path)
    };

    /// <summary>
    /// 检查仓库 ID 格式：官方仓库固定为 <c>official</c>，其他仓库为 <c>rep_</c> + 16 位短 ID。
    /// ID 会直接作为目录名，因此格式必须严格限定。
    /// </summary>
    public static bool IsValidRepositoryId(string? repositoryId)
        => repositoryId == ScriptRepositoryStore.OfficialRepositoryId || ShortId.IsMatch(repositoryId, "rep");

    /// <summary>拒绝路径逃逸和无效身份。</summary>
    public void Validate()
    {
        if (!IsValidRepositoryId(RepositoryId) || string.IsNullOrWhiteSpace(RelativePath))
            throw new ArgumentException("仓库资源身份或路径无效。");
        if (ScriptRepositorySnapshot.NormalizePath(RelativePath) != RelativePath)
            throw new ArgumentException("仓库资源路径必须使用规范化相对路径。");
    }
}
