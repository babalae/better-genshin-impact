using System.Collections.Generic;

namespace BetterGenshinImpact.Core.Plugins.Store;

// 插件商店索引 store.json 的模型。使用 Global.ManifestJsonOptions（snake_case）读取，未知字段忽略。
// 格式见 Docs/design/plugin-store.md 第 3 节。解析后由 PluginStoreIndexParser 校验，并把相对地址换成绝对地址。
// 宿主内部类型，不承诺兼容，插件不要使用。

/// <summary>
/// 商店索引。
/// </summary>
public sealed class PluginStoreIndex
{
    /// <summary>
    /// 索引格式版本，目前为 1。
    /// </summary>
    public int SchemaVersion { get; set; }

    /// <summary>
    /// 商店名称，可为空。
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 索引生成时间（ISO 8601），可为空。
    /// </summary>
    public string UpdatedAt { get; set; } = string.Empty;

    /// <summary>
    /// 默认的 NuGet v3 服务索引地址，NuGet 来源没有写 source 时使用。解析后不为空。
    /// </summary>
    public string NugetSource { get; set; } = string.Empty;

    /// <summary>
    /// 分类。
    /// </summary>
    public List<StoreCategory> Categories { get; set; } = [];

    /// <summary>
    /// 插件。
    /// </summary>
    public List<StorePlugin> Plugins { get; set; } = [];
}

/// <summary>
/// 商店分类。
/// </summary>
public sealed class StoreCategory
{
    /// <summary>
    /// 分类标识。
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// 显示名称。
    /// </summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// 商店中的一个插件。
/// </summary>
public sealed class StorePlugin
{
    /// <summary>
    /// 插件标识，与插件清单的 id 相同。
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// 显示名称。
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 一句话说明。
    /// </summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>
    /// 作者。
    /// </summary>
    public List<string> Authors { get; set; } = [];

    /// <summary>
    /// 所属分类的标识。解析后只保留索引中声明过的分类。
    /// </summary>
    public List<string> Categories { get; set; } = [];

    /// <summary>
    /// 主页，只接受 http、https，可为空。
    /// </summary>
    public string Homepage { get; set; } = string.Empty;

    /// <summary>
    /// 图标地址，可为空。
    /// </summary>
    public string Icon { get; set; } = string.Empty;

    /// <summary>
    /// 封面地址，可为空。
    /// </summary>
    public string Cover { get; set; } = string.Empty;

    /// <summary>
    /// 截图地址。
    /// </summary>
    public List<string> Screenshots { get; set; } = [];

    /// <summary>
    /// 说明文档（Markdown）地址，可为空。
    /// </summary>
    public string Readme { get; set; } = string.Empty;

    /// <summary>
    /// 版本，解析后按版本从高到低排列，只含正式版。
    /// </summary>
    public List<StorePluginVersion> Versions { get; set; } = [];
}

/// <summary>
/// 商店插件的一个版本。
/// </summary>
public sealed class StorePluginVersion
{
    /// <summary>
    /// 插件版本，Semver。
    /// </summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// 编译时使用的开发包版本，即支持的最低 BetterGI 版本。
    /// </summary>
    public string SdkVersion { get; set; } = string.Empty;

    /// <summary>
    /// 支持的最高 BetterGI 版本，空字符串表示不限。
    /// </summary>
    public string MaxHostVersion { get; set; } = string.Empty;

    /// <summary>
    /// 这个版本是否为补丁插件，与插件清单的 patch 相同；安装时核对，不一致则取消安装。
    /// </summary>
    public bool Patch { get; set; }

    /// <summary>
    /// 发布日期，可为空。
    /// </summary>
    public string ReleasedAt { get; set; } = string.Empty;

    /// <summary>
    /// 更新日志，可为空。
    /// </summary>
    public string Changelog { get; set; } = string.Empty;

    /// <summary>
    /// 安装包来源，按顺序尝试。
    /// </summary>
    public List<StorePackageSource> Packages { get; set; } = [];
}

/// <summary>
/// 安装包的一个来源：直接地址（url）或 NuGet 包（nuget），二选一。
/// </summary>
public sealed class StorePackageSource
{
    /// <summary>
    /// 直接下载地址，.zip 或 .nupkg。
    /// </summary>
    public string? Url { get; set; }

    /// <summary>
    /// 与 <see cref="Url"/> 内容完全相同的备用地址。
    /// </summary>
    public List<string> Mirrors { get; set; } = [];

    /// <summary>
    /// NuGet 包。
    /// </summary>
    public StoreNuGetPackage? Nuget { get; set; }

    /// <summary>
    /// 该来源实际下载到的文件大小。
    /// </summary>
    public long Size { get; set; }

    /// <summary>
    /// 该来源实际下载到的文件的 SHA256。
    /// </summary>
    public string? Sha256 { get; set; }

    /// <summary>
    /// 该来源实际下载到的文件的 SHA512，没有 SHA256 时使用。
    /// </summary>
    public string? Sha512 { get; set; }
}

/// <summary>
/// NuGet 包来源。版本使用所在版本条目的 version。
/// </summary>
public sealed class StoreNuGetPackage
{
    /// <summary>
    /// NuGet 包标识。
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// NuGet v3 服务索引地址；为空时使用索引的 nuget_source。解析后不为空。
    /// </summary>
    public string? Source { get; set; }
}
