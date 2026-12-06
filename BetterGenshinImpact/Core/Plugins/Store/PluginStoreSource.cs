using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.Core.Plugins.Store;

/// <summary>
/// 一个插件商店源：索引 store.json 的地址。内置源中的插件标为官方，自定义源中的标为第三方，信任级别不由索引自己声明。
/// </summary>
/// <param name="Id">源标识。内置源为 official_*，自定义源为 custom_*。</param>
/// <param name="Name">显示名称。</param>
/// <param name="IndexUrl">索引地址。</param>
/// <param name="IsBuiltin">是否为内置的官方源。</param>
public sealed record PluginStoreSource(string Id, string Name, Uri IndexUrl, bool IsBuiltin)
{
    /// <summary>
    /// 官方源（CNB），国内访问。
    /// </summary>
    public static PluginStoreSource OfficialCnb { get; } = new("official_cnb", "官方（CNB）",
        new Uri("https://cnb.cool/bettergi/bettergi-plugins/-/git/raw/store/store.json"), true);

    /// <summary>
    /// 官方源（GitHub）。
    /// </summary>
    public static PluginStoreSource OfficialGitHub { get; } = new("official_github", "官方（GitHub）",
        new Uri("https://raw.githubusercontent.com/babalae/bettergi-plugins/store/store.json"), true);

    /// <summary>
    /// 内置源，按源选择框中的顺序排列。
    /// </summary>
    public static IReadOnlyList<PluginStoreSource> Builtin { get; } = [OfficialCnb, OfficialGitHub];

    /// <summary>
    /// 源地址是否可用：https，或本机调试用的 http://localhost、http://127.0.0.1。
    /// </summary>
    public static bool IsAllowedUrl(Uri url)
        => url.IsAbsoluteUri
           && (url.Scheme == Uri.UriSchemeHttps
               || (url.Scheme == Uri.UriSchemeHttp && (url.IsLoopback || url.Host == "localhost")));
}

/// <summary>
/// 插件商店的错误：索引无法读取、格式不对，或安装包无法下载。消息直接显示给用户。
/// </summary>
public sealed class PluginStoreException(string message, Exception? innerException = null) : Exception(message, innerException);
