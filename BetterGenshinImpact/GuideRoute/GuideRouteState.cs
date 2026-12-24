using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.GuideRoute;

/// <summary>
/// 视频跟跑的界面状态，供小窗显示。只在界面线程修改
/// </summary>
public partial class GuideRouteState : ObservableObject
{
    /// <summary>
    /// 状态说明，例如“已识别到后面 68 秒”，未开启时为空
    /// </summary>
    [ObservableProperty]
    private string _statusText = string.Empty;
}
