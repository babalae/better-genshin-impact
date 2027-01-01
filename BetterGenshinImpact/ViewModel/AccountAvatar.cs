using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 账号头像：圆形底色加名称的第一个字。标题栏的账号切换器和“管理账号”窗口共用，同一个账号在各处颜色相同。
/// </summary>
public static class AccountAvatar
{
    /// <summary>头像底色，按账号在列表中的顺序取用，账号较多时循环。文字固定为深色，浅色和深色主题共用。</summary>
    private static readonly Brush[] Brushes =
        new[] { 0xF2BE7E, 0xA3D0F5, 0xC9B5EE, 0x9ADBC5, 0xF2A9A0, 0xEDB3D2 }.Select(CreateBrush).ToArray();

    /// <summary>取得头像底色。</summary>
    /// <param name="index">账号在列表中的序号</param>
    public static Brush GetBrush(int index) => Brushes[index % Brushes.Length];

    /// <summary>取得头像中的文字；名称为空时返回空字符串。</summary>
    /// <param name="name">账号名称</param>
    public static string GetText(string name) => StringInfo.GetNextTextElement(name.Trim());

    /// <summary>由 RGB 值建立冻结的画刷。</summary>
    /// <param name="rgb">颜色，如 0xF2BE7E</param>
    private static Brush CreateBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}
