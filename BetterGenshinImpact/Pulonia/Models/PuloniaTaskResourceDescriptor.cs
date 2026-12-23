using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Script.Repositories;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 任务创建资源索引中的一项本地能力资源，不包含路线正文或脚本运行时对象。
/// </summary>
public sealed class PuloniaTaskResourceDescriptor
{
    /// <summary>
    /// 列表中展示的简短名称。
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// 相对能力资源根目录的持久化路径。
    /// </summary>
    public string RelativePath { get; }

    /// <summary>
    /// 仅用于读取预览和建立目录引用的完整本地路径。
    /// </summary>
    public string FullPath { get; }

    /// <summary>仓库资源的稳定定位；本地资源为空。预览时按需提取。</summary>
    public ScriptResourceReference? Resource { get; }

    /// <summary>
    /// 列表中展示的目录或相对位置。
    /// </summary>
    public string Location { get; }

    /// <summary>
    /// 资源是目录还是单个文件。
    /// </summary>
    public bool IsDirectory { get; }

    /// <summary>
    /// 当前目录是不是能力资源根目录。
    /// </summary>
    public bool IsRootDirectory { get; }

    /// <summary>
    /// 文件大小；目录使用零。
    /// </summary>
    public long Size { get; }

    /// <summary>
    /// 资源最后修改时间。
    /// </summary>
    public DateTime LastWriteTime { get; }

    /// <summary>
    /// 目录下可添加的资源文件数量；普通文件和 JS 项目使用零。
    /// </summary>
    public int ChildResourceCount { get; }

    /// <summary>仓库索引中的标签，例如“战斗”“纳西妲”；目录和本地资源为空。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>仓库索引中的脚本版本；只有仓库 JS 项目提供。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>仓库索引中的作者名称，第一位为主要作者；只有仓库 JS 项目提供。</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>仓库索引中的说明；JS 项目的第一段是脚本的显示名称，没有说明时为空。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// 首次搜索时拼接的组合文本；索引被缓存复用，每次输入都重新拼接会产生大量临时字符串。
    /// </summary>
    private string? _searchText;

    /// <summary>
    /// 搜索使用的组合文本。
    /// </summary>
    public string SearchText => _searchText ??= DisplayName + "\n" + RelativePath + "\n" + Location;

    /// <summary>
    /// 建立一项不可变资源描述。
    /// </summary>
    public PuloniaTaskResourceDescriptor(string displayName, string relativePath, string fullPath,
        string location, bool isDirectory, bool isRootDirectory, long size, DateTime lastWriteTime,
        int childResourceCount, ScriptResourceReference? resource = null)
    {
        DisplayName = displayName;
        RelativePath = relativePath;
        FullPath = fullPath;
        Resource = resource;
        Location = location;
        IsDirectory = isDirectory;
        IsRootDirectory = isRootDirectory;
        Size = size;
        LastWriteTime = lastWriteTime;
        ChildResourceCount = childResourceCount;
    }

    /// <summary>保留资源身份，为已经提取的内容提供本地预览路径。</summary>
    public PuloniaTaskResourceDescriptor WithFullPath(string path) => new(DisplayName, RelativePath, path,
        Location, IsDirectory, IsRootDirectory, Size, LastWriteTime, ChildResourceCount, Resource)
    {
        Tags = Tags,
        Version = Version,
        Authors = Authors,
        Description = Description
    };
}
