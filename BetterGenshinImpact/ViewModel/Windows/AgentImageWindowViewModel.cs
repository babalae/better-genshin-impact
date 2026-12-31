using BetterGenshinImpact.Service.Agent.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.Generic;

namespace BetterGenshinImpact.ViewModel.Windows;

/// <summary>放大查看助手截取的画面，可以前后切换。</summary>
public sealed partial class AgentImageWindowViewModel : ObservableObject
{
    /// <summary>对话中的全部画面，最早的在前。</summary>
    private readonly List<AgentImage> _images;

    /// <summary>当前画面的序号，从 0 开始。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Current))]
    [NotifyPropertyChangedFor(nameof(Position))]
    [NotifyCanExecuteChangedFor(nameof(PreviousCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private int _index;

    /// <summary>当前画面。</summary>
    public AgentImage Current => _images[Index];

    /// <summary>当前是第几张。</summary>
    public string Position => $"{Index + 1} / {_images.Count}";

    /// <param name="images">对话中的全部画面。</param>
    /// <param name="current">先显示的画面，是其中一张。</param>
    public AgentImageWindowViewModel(IEnumerable<AgentImage> images, AgentImage current)
    {
        _images = [.. images];
        _index = _images.IndexOf(current);
    }

    /// <summary>显示上一张。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevious))]
    private void Previous() => Index--;

    /// <summary>显示下一张。</summary>
    [RelayCommand(CanExecute = nameof(HasNext))]
    private void Next() => Index++;

    /// <summary>前面是否还有。</summary>
    private bool HasPrevious() => Index > 0;

    /// <summary>后面是否还有。</summary>
    private bool HasNext() => Index < _images.Count - 1;
}
