using System.Collections.Generic;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>从页面 XAML 中提取的一个设置项。</summary>
/// <param name="IsCard">是否为整张卡片，否则为卡片里的一行</param>
/// <param name="Path">从外到内的各级名称，最后一项是本设置项</param>
/// <param name="Description">说明文字，没有时为空</param>
/// <param name="Keywords">常用说法</param>
public sealed record SettingXamlItem(bool IsCard, IReadOnlyList<string> Path, string Description, IReadOnlyList<string> Keywords);
