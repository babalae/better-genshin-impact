using System;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.View.Pages;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>主窗口右侧的 AI 助手是否打开，以及主窗口现在是哪个页面。</summary>
/// <param name="navigator">打开页面。</param>
public sealed partial class AgentSidePanel(ISettingNavigator navigator) : ObservableObject
{
    /// <summary>离开“AI 助手”页时回到的页面。</summary>
    private Type _lastPage = typeof(HomePage);

    /// <summary>是否打开。</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>当前是否在“AI 助手”页；此时对话已经在页面上，不重复显示。</summary>
    [ObservableProperty]
    private bool _isOnAgentPage;

    /// <summary>右侧旁边显示的页面；在“AI 助手”页时为 null。</summary>
    public Type? CurrentPage => IsOnAgentPage ? null : _lastPage;

    /// <summary>主窗口换了页面。</summary>
    public void ChangePage(NavigatedEventArgs args)
    {
        IsOnAgentPage = args.Page is AgentPage;
        if (!IsOnAgentPage)
        {
            _lastPage = args.Page.GetType();
        }
    }

    /// <summary>打开或收起；在“AI 助手”页时把对话移到右侧，回到之前的页面。</summary>
    public void Toggle()
    {
        if (IsOnAgentPage)
        {
            OpenBeside(_lastPage);
        }
        else
        {
            IsOpen = !IsOpen;
        }
    }

    /// <summary>打开“AI 助手”页，对话占满整页。</summary>
    public void Expand() => navigator.OpenPage(typeof(AgentPage));

    /// <summary>打开一个页面，对话留在右侧。</summary>
    /// <param name="pageType">页面。</param>
    public void OpenBeside(Type pageType)
    {
        KeepConversation(pageType);
        navigator.OpenPage(pageType);
    }

    /// <summary>从“AI 助手”页去别的页面之前打开右侧，对话才不会从眼前消失。</summary>
    /// <param name="pageType">要去的页面。</param>
    public void KeepConversation(Type pageType)
    {
        if (IsOnAgentPage && pageType != typeof(AgentPage))
        {
            IsOpen = true;
        }
    }
}
