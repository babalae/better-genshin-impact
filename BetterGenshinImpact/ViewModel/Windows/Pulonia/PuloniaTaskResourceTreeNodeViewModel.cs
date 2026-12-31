using System.Collections.Generic;
using BetterGenshinImpact.Pulonia.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 地图追踪资源选择树中的一个目录或路线文件节点。
/// 树按展开状态平铺成列表显示，展开与折叠由创建弹窗视图模型统一处理。
/// </summary>
public partial class PuloniaTaskResourceTreeNodeViewModel : ObservableObject
{
    /// <summary>
    /// 每一层的缩进宽度，与展开箭头列同宽，保持原目录树的层级位置。
    /// </summary>
    private const double IndentStep = 22;

    /// <summary>
    /// 当前节点对应的轻量资源描述。
    /// </summary>
    public PuloniaTaskResourceDescriptor Resource { get; }

    /// <summary>
    /// 上一级目录节点；根目录为空。
    /// </summary>
    public PuloniaTaskResourceTreeNodeViewModel? Parent { get; }

    /// <summary>
    /// 当前节点的子目录和路线文件；建立目录树时填充，之后不再变化。
    /// </summary>
    public List<PuloniaTaskResourceTreeNodeViewModel> Children { get; } = [];

    /// <summary>
    /// 节点所在层级，根目录为 0。
    /// </summary>
    public int Depth { get; }

    /// <summary>
    /// 平铺列表中按层级缩进的宽度。
    /// </summary>
    public double IndentWidth => Depth * IndentStep;

    /// <summary>
    /// 是否有可展开的子项，用于显示展开箭头。
    /// </summary>
    public bool HasChildren => Children.Count > 0;

    /// <summary>
    /// 树中展示的资源名称。
    /// </summary>
    public string DisplayName => Resource.DisplayName;

    /// <summary>
    /// 树中用于提示的相对路径。
    /// </summary>
    public string RelativePath => Resource.RelativePath;

    /// <summary>
    /// 当前节点是否为目录。
    /// </summary>
    public bool IsDirectory => Resource.IsDirectory;

    /// <summary>
    /// 当前节点是否展开；只应经创建弹窗视图模型修改，以便同步平铺列表。
    /// </summary>
    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>
    /// 建立一个资源树节点。
    /// </summary>
    /// <param name="resource">节点对应的资源。</param>
    /// <param name="parent">上一级目录节点；根目录为空。</param>
    /// <param name="isExpanded">初始是否展开。</param>
    public PuloniaTaskResourceTreeNodeViewModel(PuloniaTaskResourceDescriptor resource,
        PuloniaTaskResourceTreeNodeViewModel? parent, bool isExpanded)
    {
        Resource = resource;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
        _isExpanded = isExpanded;
    }
}
