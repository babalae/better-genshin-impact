using System;
using System.Windows.Media;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 添加 JS 脚本窗口的一个分类筛选项。
/// </summary>
/// <param name="Category">用途分类；“全部”为空。</param>
public sealed record PuloniaJavaScriptCategoryOption(JsScriptCategory? Category)
{
    /// <summary>分类名称。</summary>
    public string Name => I18nService.Instance.Translate(Category switch
    {
        null => "全部",
        JsScriptCategory.Combat => "战斗",
        JsScriptCategory.Daily => "日常",
        JsScriptCategory.Gathering => "采集",
        JsScriptCategory.Artifact => "圣遗物",
        JsScriptCategory.Crafting => "制作",
        JsScriptCategory.Friendship => "好感",
        JsScriptCategory.Minigame => "玩法",
        JsScriptCategory.Tool => "工具",
        JsScriptCategory.Other => "其他",
        _ => throw new ArgumentOutOfRangeException(nameof(Category), Category, null)
    });

    /// <summary>与封面同色系的代表色；“全部”没有颜色。</summary>
    public Brush? Accent => Category is { } category ? JsScriptCover.GetAccent(category) : null;

    /// <summary>是否显示代表色。</summary>
    public bool HasAccent => Category is not null;
}
