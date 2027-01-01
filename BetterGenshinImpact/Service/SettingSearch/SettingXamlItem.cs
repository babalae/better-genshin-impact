using System.Collections.Generic;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>从页面 XAML 中提取的一个设置项。</summary>
/// <param name="IsCard">是否为整张卡片，否则为卡片里的一行</param>
/// <param name="Path">从外到内的各级名称，最后一项是本设置项</param>
/// <param name="Description">说明文字，没有时为空</param>
/// <param name="Keywords">常用说法</param>
/// <param name="Bindings">其中的控件绑定的设置</param>
public sealed record SettingXamlItem(bool IsCard, IReadOnlyList<string> Path, string Description, IReadOnlyList<string> Keywords,
    IReadOnlyList<SettingXamlBinding> Bindings);

/// <summary>绑定某个设置的设置项和控件。</summary>
/// <param name="Entry">可以跳转的条目</param>
/// <param name="Item">设置项</param>
/// <param name="Binding">绑定它的控件</param>
public sealed record SettingBinding(SettingSearchEntry Entry, SettingXamlItem Item, SettingXamlBinding Binding);

/// <summary>一个控件绑定的设置。</summary>
/// <param name="Path">属性路径，例如 <c>Config.AutoPickConfig.PickKey</c></param>
/// <param name="Label">同一行有多个控件时，紧挨在这个控件前面的文字；没有时为 null</param>
public sealed record SettingXamlBinding(string Path, string? Label);
