using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.I18n;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// “在哪里玩”的名称、说明和图标。
/// </summary>
public static class GamePlaceText
{
    /// <summary>名称。</summary>
    /// <param name="place">在哪里玩</param>
    public static string GetName(GamePlace place) => place switch
    {
        GamePlace.Desktop => I18nService.Instance.Translate("桌面分身"),
        GamePlace.Cloud => I18nService.Instance.Translate("网页版云原神"),
        _ => I18nService.Instance.Translate("本机")
    };

    /// <summary>与其他选项的主要区别。</summary>
    /// <param name="place">在哪里玩</param>
    public static string GetDescription(GamePlace place) => place switch
    {
        GamePlace.Desktop => I18nService.Instance.Translate("不占用鼠标键盘"),
        GamePlace.Cloud => I18nService.Instance.Translate("不用安装游戏"),
        _ => I18nService.Instance.Translate("会占用鼠标键盘")
    };

    /// <summary>图标。</summary>
    /// <param name="place">在哪里玩</param>
    public static SymbolRegular GetIcon(GamePlace place) => place switch
    {
        GamePlace.Desktop => SymbolRegular.DesktopCursor24,
        GamePlace.Cloud => SymbolRegular.Cloud24,
        _ => SymbolRegular.Desktop24
    };
}
