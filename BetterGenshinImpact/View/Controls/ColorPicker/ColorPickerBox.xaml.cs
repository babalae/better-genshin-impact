using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.View.Controls.ColorPicker;

/// <summary>
/// 取色器：按钮显示当前颜色，点击弹出饱和度/明度面板、色相条、透明度条、十六进制输入与常用颜色。
/// 颜色值格式由 ColorFormat 决定：默认为 WPF 颜色字符串，读取时兼容 #RRGGBB、#AARRGGBB 与颜色名称，写回统一为 #AARRGGBB；
/// 设为 Rgba 时读写 #RRGGBBAA（兼容 #RRGGBB）
/// </summary>
public partial class ColorPickerBox : UserControl
{
    /// <summary>
    /// 颜色值，默认双向绑定
    /// </summary>
    public static readonly DependencyProperty ColorTextProperty =
        DependencyProperty.Register(
            nameof(ColorText),
            typeof(string),
            typeof(ColorPickerBox),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnColorTextChanged));

    /// <summary>
    /// 颜色值的字符串格式，默认 #AARRGGBB
    /// </summary>
    public static readonly DependencyProperty ColorFormatProperty =
        DependencyProperty.Register(
            nameof(ColorFormat),
            typeof(ColorTextFormat),
            typeof(ColorPickerBox),
            new PropertyMetadata(ColorTextFormat.Argb, OnColorFormatChanged));

    /// <summary>
    /// 常用颜色，含几档半透明底色；预设值统一按 #AARRGGBB 书写，与 ColorFormat 无关
    /// </summary>
    private static IReadOnlyList<ColorPreset> Presets =>
    [
        new(I18nService.Instance.Translate("透明"), "#00000000"),
        new(I18nService.Instance.Translate("白色"), "#FFFFFFFF"),
        new(I18nService.Instance.Translate("冰蓝白"), "#FFE6F0FF"),
        new(I18nService.Instance.Translate("浅灰色"), "#FFD3D3D3"),
        new(I18nService.Instance.Translate("黑色"), "#FF000000"),
        new(I18nService.Instance.Translate("半透明黑色"), "#80000000"),
        new(I18nService.Instance.Translate("深蓝灰底板"), "#D9161B26"),
        new(I18nService.Instance.Translate("淡金色"), "#FFE0C38C"),
        new(I18nService.Instance.Translate("红色"), "#FFFF4D4F"),
        new(I18nService.Instance.Translate("橙色"), "#FFFFA940"),
        new(I18nService.Instance.Translate("黄色"), "#FFFFE066"),
        new(I18nService.Instance.Translate("绿色"), "#FF73D13D"),
        new(I18nService.Instance.Translate("青色"), "#FF36CFC9"),
        new(I18nService.Instance.Translate("蓝色"), "#FF4096FF"),
        new(I18nService.Instance.Translate("紫色"), "#FF9254DE"),
        new(I18nService.Instance.Translate("粉色"), "#FFFF85C0"),
    ];

    // 当前颜色的 HSV 与透明度分量，色相单独保存，避免饱和度或明度为 0 时丢失色相
    private double _hue;
    private double _saturation;
    private double _value = 1;
    private double _alpha = 1;

    /// <summary>
    /// 正在由控件内部写回 ColorText，此时不再反向解析
    /// </summary>
    private bool _isWritingColorText;

    public ColorPickerBox()
    {
        InitializeComponent();
        PresetList.ItemsSource = Presets;
        UpdateHexToolTip();
        UpdateVisuals();
    }

    /// <summary>
    /// 颜色值，格式见 ColorFormat
    /// </summary>
    public string ColorText
    {
        get => (string)GetValue(ColorTextProperty);
        set => SetValue(ColorTextProperty, value);
    }

    /// <summary>
    /// 颜色值的字符串格式
    /// </summary>
    public ColorTextFormat ColorFormat
    {
        get => (ColorTextFormat)GetValue(ColorFormatProperty);
        set => SetValue(ColorFormatProperty, value);
    }

    /// <summary>
    /// 外部设置颜色值时同步 HSV 分量与界面
    /// </summary>
    private static void OnColorTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (ColorPickerBox)d;
        if (picker._isWritingColorText)
        {
            return;
        }

        if (picker.TryParseColorText(e.NewValue as string, out var color))
        {
            picker.LoadColor(color);
        }

        picker.UpdateVisuals();
    }

    /// <summary>
    /// 格式变化时按新格式重新解析当前颜色值
    /// </summary>
    private static void OnColorFormatChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (ColorPickerBox)d;
        if (picker.TryParseColorText(picker.ColorText, out var color))
        {
            picker.LoadColor(color);
        }

        picker.UpdateHexToolTip();
        picker.UpdateVisuals();
    }

    /// <summary>
    /// 按 ColorFormat 解析颜色字符串
    /// </summary>
    private bool TryParseColorText(string? text, out Color color)
    {
        if (ColorFormat == ColorTextFormat.Rgba)
        {
            var parsed = OverlayStyleHelper.ParseRgbaHexColor(text);
            color = parsed ?? default;
            return parsed.HasValue;
        }

        return OverlayStyleHelper.TryParseColor(text, out color);
    }

    /// <summary>
    /// 按 ColorFormat 输出颜色字符串
    /// </summary>
    private string FormatColor(Color color) => ColorFormat == ColorTextFormat.Rgba
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}"
        : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>
    /// 输入框提示与当前格式保持一致
    /// </summary>
    private void UpdateHexToolTip()
    {
        HexTextBox.ToolTip = ColorFormat == ColorTextFormat.Rgba
            ? I18nService.Instance.Translate("格式为 #RRGGBBAA 或 #RRGGBB，AA 为不透明度")
            : I18nService.Instance.Translate("格式为 #AARRGGBB 或 #RRGGBB，AA 为不透明度");
    }

    /// <summary>
    /// 由颜色计算 HSV 分量
    /// </summary>
    private void LoadColor(Color color)
    {
        var r = color.R / 255d;
        var g = color.G / 255d;
        var b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        if (delta > 0)
        {
            double hue;
            if (max == r)
            {
                hue = (g - b) / delta % 6;
            }
            else if (max == g)
            {
                hue = (b - r) / delta + 2;
            }
            else
            {
                hue = (r - g) / delta + 4;
            }

            _hue = (hue * 60 + 360) % 360;
        }

        _saturation = max <= 0 ? 0 : delta / max;
        _value = max;
        _alpha = color.A / 255d;
    }

    /// <summary>
    /// 由 HSV 分量计算颜色
    /// </summary>
    private static Color FromHsv(double hue, double saturation, double value, double alpha)
    {
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - c;
        var (r, g, b) = (hue % 360) switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };

        return Color.FromArgb(ToByte(alpha), ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private Color CurrentColor => FromHsv(_hue, _saturation, _value, _alpha);

    /// <summary>
    /// 用户操作后写回颜色值并刷新界面
    /// </summary>
    private void CommitColor()
    {
        _isWritingColorText = true;
        try
        {
            ColorText = FormatColor(CurrentColor);
        }
        finally
        {
            _isWritingColorText = false;
        }

        UpdateVisuals();
    }

    /// <summary>
    /// 刷新色块、渐变层、拇指位置与文本
    /// </summary>
    private void UpdateVisuals()
    {
        var color = CurrentColor;
        var opaque = Color.FromRgb(color.R, color.G, color.B);
        var swatch = CreateBrush(color);

        TriggerSwatch.Background = swatch;
        PreviewSwatch.Background = swatch;
        TriggerText.Text = string.IsNullOrWhiteSpace(ColorText) ? FormatColor(color) : ColorText;
        SvHueLayer.Background = CreateBrush(FromHsv(_hue, 1, 1, 1));

        var alphaGradient = new LinearGradientBrush(Color.FromArgb(0, opaque.R, opaque.G, opaque.B), opaque, 0);
        alphaGradient.Freeze();
        AlphaGradientLayer.Background = alphaGradient;

        if (!HexTextBox.IsKeyboardFocusWithin)
        {
            HexTextBox.Text = FormatColor(color);
        }

        AlphaPercentText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", _alpha * 100);
        UpdateThumbs();
    }

    /// <summary>
    /// 按当前分量定位拇指
    /// </summary>
    private void UpdateThumbs()
    {
        Canvas.SetLeft(SvThumb, _saturation * SvArea.ActualWidth - SvThumb.Width / 2);
        Canvas.SetTop(SvThumb, (1 - _value) * SvArea.ActualHeight - SvThumb.Height / 2);
        Canvas.SetLeft(HueThumb, _hue / 360 * HueArea.ActualWidth - HueThumb.Width / 2);
        Canvas.SetLeft(AlphaThumb, _alpha * AlphaArea.ActualWidth - AlphaThumb.Width / 2);
    }

    private static SolidColorBrush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    #region 交互

    private void ColorPopup_OnOpened(object? sender, EventArgs e)
    {
        UpdateVisuals();
    }

    private void PickArea_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateThumbs();
    }

    private void PickArea_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement area)
        {
            return;
        }

        area.CaptureMouse();
        PickAt(area, e.GetPosition(area));
        e.Handled = true;
    }

    private void PickArea_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { IsMouseCaptured: true } area)
        {
            PickAt(area, e.GetPosition(area));
        }
    }

    private void PickArea_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement area)
        {
            area.ReleaseMouseCapture();
        }
    }

    /// <summary>
    /// 根据鼠标在取色区域中的位置更新对应分量
    /// </summary>
    private void PickAt(FrameworkElement area, Point position)
    {
        if (area.ActualWidth <= 0 || area.ActualHeight <= 0)
        {
            return;
        }

        var x = Math.Clamp(position.X / area.ActualWidth, 0, 1);
        var y = Math.Clamp(position.Y / area.ActualHeight, 0, 1);
        if (ReferenceEquals(area, SvArea))
        {
            _saturation = x;
            _value = 1 - y;
        }
        else if (ReferenceEquals(area, HueArea))
        {
            _hue = x * 360 % 360;
        }
        else if (ReferenceEquals(area, AlphaArea))
        {
            _alpha = x;
        }

        CommitColor();
    }

    private void HexTextBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyHexText();
            e.Handled = true;
        }
    }

    private void HexTextBox_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ApplyHexText();
    }

    /// <summary>
    /// 应用输入的颜色值，无效时恢复为当前颜色
    /// </summary>
    private void ApplyHexText()
    {
        if (TryParseColorText(HexTextBox.Text, out var color))
        {
            LoadColor(color);
            CommitColor();
        }

        HexTextBox.Text = FormatColor(CurrentColor);
    }

    private void Preset_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ColorPreset preset }
            && OverlayStyleHelper.TryParseColor(preset.Value, out var color))
        {
            LoadColor(color);
            CommitColor();
        }
    }

    #endregion

    /// <summary>
    /// 常用颜色项
    /// </summary>
    public sealed class ColorPreset
    {
        public ColorPreset(string name, string value)
        {
            DisplayName = name;
            Value = value;
            Brush = CreateBrush(OverlayStyleHelper.ParseColorOrDefault(value, Colors.Transparent));
        }

        /// <summary>
        /// 显示名称（提示文字）
        /// </summary>
        public string DisplayName { get; }

        /// <summary>
        /// 颜色值
        /// </summary>
        public string Value { get; }

        /// <summary>
        /// 色块画刷
        /// </summary>
        public Brush Brush { get; }
    }
}
