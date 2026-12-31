using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace BetterGenshinImpact.Service.I18n;

/// <summary>
/// 将中文原文作为 i18n Key 使用，例如：Text="{i18n:T 用户设置}"。
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    private static readonly IValueConverter TranslationConverter = new RevisionToTranslationConverter();

    public TExtension(string key)
    {
        Key = key;
    }

    [ConstructorArgument("key")]
    public string Key { get; set; }

    /// <summary>动态文案中 {0} 对应的值，例如任务名称或数量。</summary>
    public Binding? Argument { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (IsInDesignMode(serviceProvider))
        {
            // 设计器始终显示中文 Key，不依赖语言文件和用户当前选择。
            return Key;
        }

        var binding = new Binding(nameof(I18nService.Revision))
        {
            Source = I18nService.Instance,
            Mode = BindingMode.OneWay,
            Converter = TranslationConverter,
            ConverterParameter = Key,
        };

        if (Argument is null)
        {
            return binding.ProvideValue(serviceProvider);
        }

        // 语言或业务值变化时都重新组合文案，允许译文调整参数位置。
        var formatted = new MultiBinding
        {
            Mode = BindingMode.OneWay,
            Converter = FormatConverter.Instance,
            Bindings = { binding, Argument },
        };
        return formatted.ProvideValue(serviceProvider);
    }

    /// <summary>
    /// 读取界面元素某个属性使用的中文原文，与当前界面语言无关；该属性没有使用本扩展时返回 null。
    /// </summary>
    /// <param name="target">界面元素</param>
    /// <param name="property">使用 <c>{i18n:T 原文}</c> 的属性</param>
    public static string? GetKey(DependencyObject target, DependencyProperty property)
    {
        var binding = BindingOperations.GetBinding(target, property);
        return binding is not null && ReferenceEquals(binding.Converter, TranslationConverter) ? binding.ConverterParameter as string : null;
    }

    /// <summary>
    /// 从 XAML 源码的属性值 <c>{i18n:T 原文}</c> 中取出原文；不是这种写法时返回 null。
    /// </summary>
    /// <param name="attributeValue">XAML 中的属性值</param>
    public static string? ParseKey(string attributeValue)
    {
        const string prefix = "{i18n:T ";
        if (!attributeValue.StartsWith(prefix, StringComparison.Ordinal) || !attributeValue.EndsWith('}'))
            return null;

        var key = attributeValue[prefix.Length..^1].Trim();
        var end = key.Length > 0 && key[0] == '\'' ? key.IndexOf('\'', 1) : -1;
        if (end > 0)
            key = key[1..end];
        if (key.StartsWith("{}", StringComparison.Ordinal))
            key = key[2..];
        return key.Replace(@"\\", @"\");
    }

    /// <summary>将只读参数填入已翻译的文案，不解析用户输入或译文中的其他花括号。</summary>
    private sealed class FormatConverter : IMultiValueConverter
    {
        /// <summary>所有带参数的文案共用无状态转换器。</summary>
        public static readonly FormatConverter Instance = new();

        /// <summary>绑定尚未就绪时不显示临时值。</summary>
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values[0] is not string format || values[1] == DependencyProperty.UnsetValue)
                return DependencyProperty.UnsetValue;

            return format.Replace("{0}", values[1]?.ToString());
        }

        /// <summary>翻译文案仅用于展示。</summary>
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    private static bool IsInDesignMode(IServiceProvider serviceProvider)
    {
        if ((bool)DesignerProperties.IsInDesignModeProperty
            .GetMetadata(typeof(DependencyObject)).DefaultValue)
        {
            return true;
        }

        var provideValueTarget = serviceProvider.GetService(typeof(IProvideValueTarget)) as IProvideValueTarget;
        return provideValueTarget?.TargetObject is DependencyObject dependencyObject
               && DesignerProperties.GetIsInDesignMode(dependencyObject);
    }

    private sealed class RevisionToTranslationConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return I18nService.Instance.Translate(parameter as string ?? string.Empty);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
