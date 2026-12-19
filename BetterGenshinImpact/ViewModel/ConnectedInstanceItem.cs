using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Instance;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 主窗口标题栏中一个在线子实例的展示项。实例身份只读；正在做什么由主窗口按实例键读取后填入 <see cref="Activity"/>。
/// </summary>
public sealed partial class ConnectedInstanceItem : ObservableObject
{
    /// <summary>
    /// 标题栏直接展示的最大实例图标数量。
    /// </summary>
    internal const int MaximumVisibleItems = 3;

    /// <summary>
    /// 创建一个在线子实例展示项。
    /// </summary>
    /// <param name="endpoint">已完成 IPC 登记的子实例端点。</param>
    public ConnectedInstanceItem(InstanceEndpoint endpoint)
    {
        Endpoint = endpoint;
        DisplayName = CreateDisplayName(endpoint);
        InstanceKey = TryGetInstanceKey(endpoint);
        Activity = new InstanceActivity(DisplayName, endpoint.InstanceType);
        // 悬浮提示包含正在做什么，随之更新
        Activity.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ToolTip));
    }

    /// <summary>
    /// 子实例的 IPC 端点，用于点击时重新校验并激活当前连接。
    /// </summary>
    public InstanceEndpoint Endpoint { get; }

    /// <summary>
    /// 子实例的 Pulonia 实例键，用于查找它正在执行的运行；无法确定（例如云原神实例缺少实例名）时为 null。
    /// </summary>
    public string? InstanceKey { get; }

    /// <summary>
    /// 子实例正在做什么。
    /// </summary>
    public InstanceActivity Activity { get; }

    /// <summary>
    /// 标题栏菜单中显示的实例名称。
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// 实例图标的完整悬浮提示：实例名、正在做什么与进程信息。
    /// </summary>
    public string ToolTip => $"{DisplayName}\n{Activity.StatusText}\nSession {Endpoint.WindowsSessionId} · PID {Endpoint.ProcessId}";

    /// <summary>
    /// 将已排序的端点快照转换成标题栏展示项。
    /// </summary>
    /// <param name="endpoints">在线子实例端点集合。</param>
    internal static IReadOnlyList<ConnectedInstanceItem> CreateItems(
        IEnumerable<InstanceEndpoint> endpoints)
    {
        return endpoints.Select(endpoint => new ConnectedInstanceItem(endpoint)).ToArray();
    }

    /// <summary>
    /// 取得标题栏中直接显示的前三个实例。
    /// </summary>
    /// <param name="items">全部在线子实例展示项。</param>
    internal static IReadOnlyList<ConnectedInstanceItem> GetVisibleItems(
        IReadOnlyList<ConnectedInstanceItem> items)
    {
        return items.Take(MaximumVisibleItems).ToArray();
    }

    /// <summary>
    /// 计算标题栏放不下、收进“+N”的实例数量。
    /// </summary>
    /// <param name="items">全部在线子实例展示项。</param>
    internal static int GetOverflowCount(IReadOnlyCollection<ConnectedInstanceItem> items)
    {
        return int.Max(0, items.Count - MaximumVisibleItems);
    }

    /// <summary>
    /// 根据实例类型生成适合标题栏展示的名称。
    /// </summary>
    /// <param name="endpoint">在线子实例端点。</param>
    private static string CreateDisplayName(InstanceEndpoint endpoint)
    {
        return endpoint.InstanceType switch
        {
            BetterGiInstanceType.ChildSession => $"桌面分身（Session {endpoint.WindowsSessionId}）",
            BetterGiInstanceType.WebView when !string.IsNullOrWhiteSpace(endpoint.InstanceName) =>
                $"云原神 · {endpoint.InstanceName}",
            BetterGiInstanceType.WebView => $"云原神（进程 {endpoint.ProcessId}）",
            _ => $"子实例（进程 {endpoint.ProcessId}）"
        };
    }

    /// <summary>
    /// 由端点得到 Pulonia 实例键；类型未知或云原神实例名不合法时返回 null。
    /// </summary>
    /// <param name="endpoint">在线子实例端点。</param>
    private static string? TryGetInstanceKey(InstanceEndpoint endpoint)
    {
        if (endpoint.InstanceType is not (BetterGiInstanceType.ChildSession or BetterGiInstanceType.WebView))
        {
            return null;
        }

        try
        {
            return PuloniaInstanceKeyProvider.GetInstanceKey(endpoint.InstanceType, endpoint.InstanceName);
        }
        catch (PuloniaTaskValidationException)
        {
            return null;
        }
    }
}
