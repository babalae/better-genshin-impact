using System.Windows;
using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls.Agent;

/// <summary>AI 助手的对话区，DataContext 为 AgentChatViewModel。</summary>
public partial class AgentChatView : UserControl
{
    /// <summary><see cref="IsCompact"/> 的依赖属性。</summary>
    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(AgentChatView), new PropertyMetadata(false));

    /// <summary>是否显示在窄的地方：减小边距，卡片中的内容改为上下排列。</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    /// <summary>建立视图。</summary>
    public AgentChatView()
    {
        InitializeComponent();
    }
}
