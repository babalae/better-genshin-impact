using BetterGenshinImpact.Helpers.Ui;
using Microsoft.Xaml.Behaviors;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>让输入框可以粘贴图片：剪贴板中是图片时交给命令处理，是文字时不受影响。</summary>
public sealed class PasteImageBehavior : Behavior<TextBox>
{
    /// <summary><see cref="Command"/> 的依赖属性。</summary>
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand),
        typeof(PasteImageBehavior), new PropertyMetadata(null));

    /// <summary>处理图片的命令，参数为剪贴板内容（IDataObject）。</summary>
    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    /// <summary>开始监听粘贴，在输入框自己处理之前。快捷键和右键菜单都会经过这里。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        CommandManager.AddPreviewExecutedHandler(AssociatedObject, OnPreviewExecuted);
    }

    /// <summary>停止监听。</summary>
    protected override void OnDetaching()
    {
        CommandManager.RemovePreviewExecutedHandler(AssociatedObject, OnPreviewExecuted);
        base.OnDetaching();
    }

    /// <summary>剪贴板中是图片时交给命令处理。</summary>
    private void OnPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste && GetImages() is { } data)
        {
            e.Handled = true;
            Command?.Execute(data);
        }
    }

    /// <summary>取得含有图片的剪贴板内容；没有图片，或剪贴板正被其他程序占用时为 null。</summary>
    private static IDataObject? GetImages()
    {
        try
        {
            return Clipboard.GetDataObject() is { } data && DataObjectImages.HasImages(data) ? data : null;
        }
        catch (COMException)
        {
            return null;
        }
    }
}
