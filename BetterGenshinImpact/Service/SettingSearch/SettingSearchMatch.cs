namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>一条搜索结果。</summary>
/// <param name="Entry">匹配的条目</param>
/// <param name="Keyword">靠常用说法匹配时为该说法，用于向用户说明原因；否则为 null</param>
/// <param name="IsDescriptionMatch">是否只有说明文字匹配</param>
public sealed record SettingSearchMatch(SettingSearchEntry Entry, string? Keyword, bool IsDescriptionMatch);
