using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Semver;

namespace BetterGenshinImpact.Core.Plugins.Store;

/// <summary>
/// 解析并校验商店索引：不合格的插件、版本、安装包来源丢弃并记日志，不影响其他条目；
/// 相对地址按索引地址解析为绝对地址；版本按从高到低排列，预发布版本忽略。规则见 Docs/design/plugin-store.md 第 3 节。
/// </summary>
internal static class PluginStoreIndexParser
{
    /// <summary>
    /// 支持的索引格式版本。
    /// </summary>
    public const int SchemaVersion = 1;

    /// <summary>
    /// 索引没有写 nuget_source 时使用的 NuGet 服务索引。
    /// </summary>
    public const string DefaultNuGetSource = "https://api.nuget.org/v3/index.json";

    /// <summary>
    /// 解析索引。
    /// </summary>
    /// <param name="json">索引内容。</param>
    /// <param name="indexUrl">索引地址，相对地址以它为基准。</param>
    /// <param name="logger">记录被丢弃的条目，可为空。</param>
    /// <exception cref="PluginStoreException">不是有效的索引，或格式版本不受支持。</exception>
    public static PluginStoreIndex Parse(string json, Uri indexUrl, ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;
        PluginStoreIndex? index;
        try
        {
            index = JsonSerializer.Deserialize<PluginStoreIndex>(json, Global.ManifestJsonOptions);
        }
        catch (JsonException e)
        {
            throw new PluginStoreException($"商店索引格式错误：{e.Message}", e);
        }

        if (index is null)
        {
            throw new PluginStoreException("商店索引为空。");
        }

        if (index.SchemaVersion > SchemaVersion)
        {
            throw new PluginStoreException("此商店源需要更新版本的 BetterGI，请更新后再使用。");
        }

        if (index.SchemaVersion < 1)
        {
            throw new PluginStoreException("不是有效的插件商店索引：缺少 schema_version。");
        }

        // 1. 默认 NuGet 源与分类
        index.NugetSource = ResolveUrl(index.NugetSource, indexUrl) ?? DefaultNuGetSource;
        index.Categories = (index.Categories ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c?.Id) && !string.IsNullOrWhiteSpace(c.Name))
            .DistinctBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
        var categoryIds = index.Categories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);

        // 2. 插件：标识重复时只取第一个
        var plugins = new List<StorePlugin>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in index.Plugins ?? [])
        {
            if (plugin is null)
            {
                continue;
            }

            var error = NormalizePlugin(plugin, indexUrl, index.NugetSource, categoryIds, logger);
            if (error is null && !ids.Add(plugin.Id))
            {
                error = "标识与前面的插件重复";
            }

            if (error is not null)
            {
                logger.LogWarning("商店索引 {Url} 中的插件 {Id} 已忽略：{Error}", indexUrl, plugin.Id, error);
                continue;
            }

            plugins.Add(plugin);
        }

        index.Plugins = plugins;
        return index;
    }

    /// <summary>
    /// 把地址解析为绝对的 http、https 地址；为空或不合法时返回 null。
    /// </summary>
    internal static string? ResolveUrl(string? value, Uri baseUrl)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(baseUrl, value.Trim(), out var uri))
        {
            return null;
        }

        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ? uri.AbsoluteUri : null;
    }

    /// <summary>
    /// 校验一个插件，原地换成绝对地址、过滤版本。
    /// </summary>
    /// <returns>不合格的原因；合格时为 null。</returns>
    private static string? NormalizePlugin(StorePlugin plugin, Uri indexUrl, string nugetSource,
        HashSet<string> categoryIds, ILogger logger)
    {
        if (!PluginCompatibility.IsValidId(plugin.Id))
        {
            return "插件标识不合法";
        }

        if (string.IsNullOrWhiteSpace(plugin.Name))
        {
            return "缺少名称";
        }

        plugin.Name = plugin.Name.Trim();
        plugin.Summary = plugin.Summary?.Trim() ?? string.Empty;
        plugin.Authors = (plugin.Authors ?? []).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList();
        plugin.Categories = (plugin.Categories ?? []).Where(categoryIds.Contains).Distinct(StringComparer.Ordinal).ToList();

        // 主页不按索引地址解析，只接受绝对地址
        plugin.Homepage = Uri.TryCreate(plugin.Homepage, UriKind.Absolute, out var homepage)
                          && (homepage.Scheme == Uri.UriSchemeHttps || homepage.Scheme == Uri.UriSchemeHttp)
            ? homepage.AbsoluteUri
            : string.Empty;
        plugin.Icon = ResolveUrl(plugin.Icon, indexUrl) ?? string.Empty;
        plugin.Cover = ResolveUrl(plugin.Cover, indexUrl) ?? string.Empty;
        plugin.Readme = ResolveUrl(plugin.Readme, indexUrl) ?? string.Empty;
        plugin.Screenshots = (plugin.Screenshots ?? [])
            .Select(s => ResolveUrl(s, indexUrl))
            .OfType<string>()
            .ToList();

        // 版本：只保留正式版和至少有一个可用来源的版本，按版本从高到低排列
        var versions = new List<(SemVersion Parsed, StorePluginVersion Version)>();
        foreach (var version in plugin.Versions ?? [])
        {
            if (version is null)
            {
                continue;
            }

            if (!SemVersion.TryParse(version.Version, SemVersionStyles.Strict, out var parsed))
            {
                logger.LogWarning("插件 {Id} 的版本号 {Version} 无效，已忽略", plugin.Id, version.Version);
                continue;
            }

            if (parsed.IsPrerelease || versions.Any(v => v.Parsed.ComparePrecedenceTo(parsed) == 0))
            {
                continue;
            }

            version.SdkVersion ??= string.Empty;
            version.MaxHostVersion ??= string.Empty;
            version.ReleasedAt ??= string.Empty;
            version.Changelog ??= string.Empty;
            version.Packages = (version.Packages ?? [])
                .Where(p => p is not null && NormalizePackage(p, indexUrl, nugetSource))
                .ToList();
            if (version.Packages.Count == 0)
            {
                logger.LogWarning("插件 {Id} {Version} 没有可用的安装包来源，已忽略", plugin.Id, version.Version);
                continue;
            }

            versions.Add((parsed, version));
        }

        if (versions.Count == 0)
        {
            return "没有可用的正式版本";
        }

        plugin.Versions = versions
            .OrderByDescending(v => v.Parsed, SemVersion.PrecedenceComparer)
            .Select(v => v.Version)
            .ToList();
        return null;
    }

    /// <summary>
    /// 校验一个安装包来源，原地换成绝对地址。
    /// </summary>
    /// <returns>是否可用。</returns>
    private static bool NormalizePackage(StorePackageSource package, Uri indexUrl, string nugetSource)
    {
        if (package.Size <= 0 || (string.IsNullOrWhiteSpace(package.Sha256) && string.IsNullOrWhiteSpace(package.Sha512)))
        {
            return false;
        }

        // url 与 nuget 二选一
        if ((package.Url is not null) == (package.Nuget is not null))
        {
            return false;
        }

        if (package.Nuget is { } nuget)
        {
            if (string.IsNullOrWhiteSpace(nuget.Id))
            {
                return false;
            }

            nuget.Id = nuget.Id.Trim();
            nuget.Source = string.IsNullOrWhiteSpace(nuget.Source) ? nugetSource : ResolveUrl(nuget.Source, indexUrl);
            package.Mirrors = [];
            return nuget.Source is not null;
        }

        package.Url = ResolveUrl(package.Url, indexUrl);
        package.Mirrors = (package.Mirrors ?? [])
            .Select(m => ResolveUrl(m, indexUrl))
            .OfType<string>()
            .ToList();
        return package.Url is not null;
    }
}
