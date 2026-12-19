using System;
using BetterGenshinImpact.Service.Instance;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// “运行于”中的一个实例：本实例（主实例本地提交）或在线子实例（经一步下发整次交给它执行）。
/// 只选择在哪里运行；为哪个账户执行由那里游戏画面中的 UID 决定。
/// </summary>
public sealed partial class PuloniaRunTargetOptionViewModel : ObservableObject
{
    /// <summary>选择变化后通知所属的“运行于”，由它处理单选与摘要。</summary>
    private readonly Action<PuloniaRunTargetOptionViewModel> _selectionChanged;

    /// <summary>实例键；刷新列表时据此保留选择。</summary>
    public string InstanceKey { get; }

    /// <summary>实例显示名，例如“主实例”“云原神 · 小号A”。</summary>
    public string InstanceName { get; }

    /// <summary>在线子实例的端点；本实例本地提交时为 null。</summary>
    public InstanceEndpoint? Endpoint { get; }

    /// <summary>是否在本实例本地提交。</summary>
    public bool IsLocal => Endpoint is null;

    /// <summary>选项身份：实例键加进程 ID。子实例重启后端点变化，列表需要重建，但仍按实例键保留选择。</summary>
    public string Identity => CreateIdentity(InstanceKey, Endpoint);

    /// <summary>是否选中；多选时用复选框，单选时用单选按钮。</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>是否允许多选（计划没有指定账户）；计划指定账户时只能选一个实例。</summary>
    [ObservableProperty] private bool _isMultiSelect = true;

    /// <summary>
    /// 建立选项。
    /// </summary>
    /// <param name="instanceKey">实例键</param>
    /// <param name="instanceName">实例显示名</param>
    /// <param name="endpoint">在线子实例端点；本实例为 null</param>
    /// <param name="selectionChanged">选择变化的回调</param>
    public PuloniaRunTargetOptionViewModel(string instanceKey, string instanceName, InstanceEndpoint? endpoint,
        Action<PuloniaRunTargetOptionViewModel> selectionChanged)
    {
        InstanceKey = instanceKey;
        InstanceName = instanceName;
        Endpoint = endpoint;
        _selectionChanged = selectionChanged;
    }

    /// <summary>
    /// 选项身份的计算规则：本实例为实例键，子实例为“实例键#进程 ID”。
    /// </summary>
    /// <param name="instanceKey">实例键</param>
    /// <param name="endpoint">在线子实例端点；本实例为 null</param>
    internal static string CreateIdentity(string instanceKey, InstanceEndpoint? endpoint)
        => endpoint is { } current ? $"{instanceKey}#{current.ProcessId}" : instanceKey;

    /// <summary>选择变化后交给所属的“运行于”处理。</summary>
    partial void OnIsSelectedChanged(bool value) => _selectionChanged(this);
}
