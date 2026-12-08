namespace BetterGenshinImpact.View.Controls.ColorPicker;

/// <summary>
/// 取色器读写颜色值时使用的字符串格式
/// </summary>
public enum ColorTextFormat
{
    /// <summary>
    /// WPF 格式：#AARRGGBB，读取时兼容 #RRGGBB 与颜色名称
    /// </summary>
    Argb,

    /// <summary>
    /// 透明度在末尾：#RRGGBBAA，读取时兼容 #RRGGBB。准星、技能 CD 等配置项使用这种格式
    /// </summary>
    Rgba,
}
