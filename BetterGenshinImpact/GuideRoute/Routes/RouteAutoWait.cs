namespace BetterGenshinImpact.GuideRoute.Routes;

/// <summary>
/// 自动等待：视频领先玩家太多时暂停，玩家追上后继续（见 Docs/design/guide-route.md 9.3 节）。
/// 只恢复由它自己暂停的视频
/// </summary>
public sealed class RouteAutoWait
{
    /// <summary>领先不超过多少秒时继续播放</summary>
    private const double ResumeSeconds = 1;

    /// <summary>
    /// 需要执行的操作
    /// </summary>
    public enum Action
    {
        /// <summary>不需要操作</summary>
        None,

        /// <summary>暂停视频</summary>
        Pause,

        /// <summary>继续播放</summary>
        Resume,
    }

    /// <summary>已经看到视频因等待而暂停。发出暂停后，页面过一会儿才会报告已暂停</summary>
    private bool _pauseSeen;

    /// <summary>用户在等待时手动继续了播放，重新就位前不再干预</summary>
    private bool _suppressed;

    /// <summary>
    /// 是否正在等待玩家
    /// </summary>
    public bool IsWaiting { get; private set; }

    /// <summary>
    /// 重新开始：拖动进度条、换视频、关闭功能后调用
    /// </summary>
    public void Reset()
    {
        IsWaiting = false;
        _pauseSeen = false;
        _suppressed = false;
    }

    /// <summary>
    /// 计算是否需要暂停或继续
    /// </summary>
    /// <param name="status">跟随状态，只在跟随中和偏离时等待</param>
    /// <param name="lead">视频领先玩家的秒数</param>
    /// <param name="paused">视频是否已暂停</param>
    /// <param name="waitSeconds">领先多少秒后等待</param>
    public Action Update(RouteFollowStatus status, double lead, bool paused, double waitSeconds)
    {
        if (IsWaiting)
        {
            _pauseSeen |= paused;
            if (_pauseSeen && !paused)
            {
                // 用户手动继续了播放
                IsWaiting = false;
                _suppressed = true;
                return Action.None;
            }

            if (lead > ResumeSeconds && status != RouteFollowStatus.NextSegment)
            {
                return Action.None;
            }

            IsWaiting = false;
            return Action.Resume;
        }

        var canWait = status is RouteFollowStatus.Following or RouteFollowStatus.Off;
        if (_suppressed || paused || !canWait || lead <= waitSeconds)
        {
            return Action.None;
        }

        IsWaiting = true;
        _pauseSeen = false;
        return Action.Pause;
    }
}
