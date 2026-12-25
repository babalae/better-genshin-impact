using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>
/// 自定义秘境的查找与校验。数据保存在 <see cref="AutoDomainConfig.CustomDomains"/>，由调用方传入。
/// </summary>
public static class CustomDomainCatalog
{
    /// <summary>按名称查找自定义秘境（名称即秘境选择框保存的值）。</summary>
    /// <param name="entries">自定义秘境列表。</param>
    /// <param name="name">秘境名称。</param>
    /// <returns>找到的自定义秘境；名称为空或不存在时为 null。</returns>
    public static CustomDomainEntry? Find(IEnumerable<CustomDomainEntry> entries, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.Ordinal));
    }

    /// <summary>去除名称中的所有空白。</summary>
    /// <param name="name">用户输入的名称。</param>
    /// <returns>去除空白后的名称。</returns>
    public static string Normalize(string? name) =>
        string.Concat((name ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));

    /// <summary>
    /// 校验新增的自定义秘境。
    /// </summary>
    /// <param name="type">秘境类型。</param>
    /// <param name="name">用户输入的秘境名称。</param>
    /// <param name="existing">已有的自定义秘境。</param>
    /// <returns>错误信息（简体中文原文，界面显示时经 I18nService 翻译）；合法时返回 null。</returns>
    public static string? Validate(string? type, string? name, IEnumerable<CustomDomainEntry> existing)
    {
        if (!CustomDomainTypes.IsValid(type))
        {
            return "请选择秘境类型";
        }

        var normalized = Normalize(name);
        if (normalized.Length == 0)
        {
            return "请输入秘境名称";
        }

        if (existing.Any(e => string.Equals(Normalize(e.Name), normalized, StringComparison.Ordinal)))
        {
            return "已存在同名的自定义秘境";
        }

        // 不与已收录的秘境比对：执行时先查已收录的秘境，同名时直接使用已收录的数据（可回退到大地图传送）
        return null;
    }
}
