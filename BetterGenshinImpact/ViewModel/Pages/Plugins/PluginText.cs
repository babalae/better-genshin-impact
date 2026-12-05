using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 插件页代码中的界面文案：以简体中文原文为键，经 <see cref="I18nService"/> 翻译。
/// </summary>
internal static class PluginText
{
    /// <summary>
    /// 翻译一段文案。
    /// </summary>
    public static string T(string text) => I18nService.Instance.Translate(text);

    /// <summary>
    /// 翻译带占位符（{0}、{1}…）的文案后填入参数。
    /// </summary>
    public static string F(string format, params object?[] args) => string.Format(T(format), args);
}
