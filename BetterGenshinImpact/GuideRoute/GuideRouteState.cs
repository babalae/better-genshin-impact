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

    /// <summary>
    /// 离线生成的菜单文字，例如“生成全程路线”“取消生成（35%）”
    /// </summary>
    [ObservableProperty]
    private string _generateText = "生成全程路线";

    /// <summary>
    /// 当前视频能否生成全程路线
    /// </summary>
    [ObservableProperty]
    private bool _canGenerate;

    /// <summary>
    /// 是否正在生成全程路线
    /// </summary>
    [ObservableProperty]
    private bool _isGenerating;

    /// <summary>
    /// 已有的路线文件来自更新版本的 BetterGI，重新生成会丢失其中较新的内容，需要用户确认
    /// </summary>
    [ObservableProperty]
    private bool _isRouteFileNewer;
}
