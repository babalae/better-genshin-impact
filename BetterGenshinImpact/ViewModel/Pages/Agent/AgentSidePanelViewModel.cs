using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>主窗口右侧的 AI 助手，与“AI 助手”页是同一个对话，见 Docs/design/ai-agent.md 第 15 节。</summary>
/// <param name="page">AI 助手页，提供对话和新对话。</param>
/// <param name="panel">是否打开和当前页面。</param>
public sealed partial class AgentSidePanelViewModel(AgentPageViewModel page, AgentSidePanel panel) : ObservableObject
{
    /// <summary>AI 助手页。</summary>
    public AgentPageViewModel Page { get; } = page;

    /// <summary>是否打开和当前页面。</summary>
    public AgentSidePanel Panel { get; } = panel;

    /// <summary>打开或收起；每次打开都先显示对话，不停在上次的设置上。</summary>
    [RelayCommand]
    private void Toggle()
    {
        Panel.Toggle();
        if (Panel.IsOpen)
        {
            Page.ReturnToChatCommand.Execute(null);
        }
    }

    /// <summary>展开成整页。</summary>
    [RelayCommand]
    private void Expand() => Panel.Expand();

    /// <summary>主窗口换了页面。</summary>
    [RelayCommand]
    private void ChangePage(NavigatedEventArgs args) => Panel.ChangePage(args);

    /// <summary>在当前页面旁边向助手提问；还没有添加模型时只填进输入框。</summary>
    /// <param name="text">问题。</param>
    public Task AskAsync(string text)
    {
        if (!Panel.IsOnAgentPage)
        {
            Panel.IsOpen = true;
        }

        // 可能正在看设置
        Page.ReturnToChatCommand.Execute(null);

        if (Page.Chat.Models.Current is not null)
        {
            return Page.Chat.Service.SendAsync(text);
        }

        Page.Chat.Input = text;
        return Task.CompletedTask;
    }
}
