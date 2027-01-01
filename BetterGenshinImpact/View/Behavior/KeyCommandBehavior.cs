using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 按下指定的键时执行命令。与 KeyBinding 的区别：命令暂时不可用时不拦截按键，例如左右键仍然移动输入框的光标。
/// </summary>
public sealed class KeyCommandBehavior : Behavior<UIElement>
{
    /// <summary><see cref="Command"/> 的依赖属性。</summary>
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand),
        typeof(KeyCommandBehavior), new PropertyMetadata(null));

    /// <summary>要处理的键，不含组合键。</summary>
    public Key Key { get; set; }

    /// <summary>执行的命令。</summary>
    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    /// <summary>命令参数。</summary>
    public object? CommandParameter { get; set; }

    /// <summary>开始监听按键。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>停止监听。</summary>
    protected override void OnDetaching()
    {
        AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
        base.OnDetaching();
    }

    /// <summary>命令可用时执行并拦截按键；输入法正在选字时按键不是 <see cref="Key"/>，不会误触发。</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key || Keyboard.Modifiers != ModifierKeys.None || Command?.CanExecute(CommandParameter) != true) return;
        e.Handled = true;
        Command.Execute(CommandParameter);
    }
}
