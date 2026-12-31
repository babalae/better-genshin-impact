using System;

namespace BetterGenshinImpact.GameTask.AutoPick;

/// <summary>
/// 滚轮拾取在本帧要做的事
/// </summary>
public enum ScrollPickStep
{
    /// <summary>
    /// 没有进行中的滚动，正常识别当前行
    /// </summary>
    Recognize,

    /// <summary>
    /// 等待画面更新，本帧不识别
    /// </summary>
    Wait,

    /// <summary>
    /// 向上滚动一格
    /// </summary>
    ScrollUp,

    /// <summary>
    /// 向下滚动一格
    /// </summary>
    ScrollDown
}

/// <summary>
/// 滚轮拾取的进度。只根据 F 键位置和时间决定本帧做什么，不接触截图和输入，所有时间单位为毫秒。
/// </summary>
public sealed class ScrollPickState
{
    /// <summary>
    /// 滚轮全部发出后，等待 F 键到达目标行的最长时间
    /// </summary>
    private const long ArriveTimeout = 300;

    /// <summary>
    /// 列表没有变化时，重复识别其他行的最短间隔
    /// </summary>
    private const long RescanInterval = 300;

    /// <summary>
    /// 两帧间隔超过该时间说明触发器被暂停过，之前的进度作废
    /// </summary>
    private const long StaleTime = 500;

    /// <summary>
    /// 连续滚动多少次都没有拾取时停止滚动
    /// </summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// 停止滚动后，过多久重新允许滚动
    /// </summary>
    private const long RetryCooldown = 3000;

    /// <summary>
    /// 还没有发出的格数，向下为正
    /// </summary>
    private int _pendingClicks;

    /// <summary>
    /// 是否已经发完滚轮，正在等待 F 键到达目标行
    /// </summary>
    private bool _isArriving;

    /// <summary>
    /// 目标行的 F 键纵坐标
    /// </summary>
    private int _targetY;

    /// <summary>
    /// 判断到达目标行时允许的纵坐标误差
    /// </summary>
    private int _tolerance;

    /// <summary>
    /// 停止等待 F 键到达的时间
    /// </summary>
    private long _arriveDeadline;

    /// <summary>
    /// 上次拾取之后滚动的次数
    /// </summary>
    private int _attempts;

    /// <summary>
    /// 滚动次数用完后，重新允许滚动的时间
    /// </summary>
    private long _retryTime;

    /// <summary>
    /// 上次识别其他行时的 F 键纵坐标、当前行文字和时间，没有识别过时为 null
    /// </summary>
    private (int PickY, string Text, long Time)? _lastScan;

    /// <summary>
    /// 上一帧的时间
    /// </summary>
    private long _lastFrameTime;

    /// <summary>
    /// 是否有进行中的滚动
    /// </summary>
    private bool IsScrolling => _pendingClicks != 0 || _isArriving;

    /// <summary>
    /// 每帧开始时调用。触发器被暂停过时丢弃之前的进度
    /// </summary>
    /// <param name="now">当前时间</param>
    public void BeginFrame(long now)
    {
        if (now - _lastFrameTime > StaleTime)
        {
            Reset();
        }

        _lastFrameTime = now;
    }

    /// <summary>
    /// 推进滚动，返回本帧要做的事。每帧最多发出一格，避免低帧率下丢失输入
    /// </summary>
    /// <param name="pickY">本帧 F 键的纵坐标</param>
    /// <param name="now">当前时间</param>
    public ScrollPickStep Next(int pickY, long now)
    {
        if (_pendingClicks != 0)
        {
            var direction = Math.Sign(_pendingClicks);
            _pendingClicks -= direction;
            if (_pendingClicks == 0)
            {
                _isArriving = true;
                _arriveDeadline = now + ArriveTimeout;
            }

            return direction > 0 ? ScrollPickStep.ScrollDown : ScrollPickStep.ScrollUp;
        }

        if (_isArriving)
        {
            if (Math.Abs(pickY - _targetY) > _tolerance && now < _arriveDeadline)
            {
                return ScrollPickStep.Wait;
            }

            // 到达或超时都回到正常识别，由当前行的文字决定是否拾取
            _isArriving = false;
        }

        return ScrollPickStep.Recognize;
    }

    /// <summary>
    /// 当前行不拾取时，判断本帧是否识别其他行；返回 true 时记下本次识别
    /// </summary>
    /// <param name="pickY">本帧 F 键的纵坐标</param>
    /// <param name="currentText">当前行的文字</param>
    /// <param name="now">当前时间</param>
    public bool TryBeginScan(int pickY, string currentText, long now)
    {
        // 1. 多次滚动都没有拾取，先停一段时间，避免来回滚动
        if (_attempts >= MaxAttempts)
        {
            if (now < _retryTime)
            {
                return false;
            }

            _attempts = 0;
        }

        // 2. 列表看起来没有变化，降低识别频率
        if (_lastScan is { } scan && scan.PickY == pickY && scan.Text == currentText && now - scan.Time < RescanInterval)
        {
            return false;
        }

        _lastScan = (pickY, currentText, now);
        return true;
    }

    /// <summary>
    /// 开始滚动到指定的行，之后由 <see cref="Next"/> 逐帧推进
    /// </summary>
    /// <param name="target">目标行</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    /// <param name="now">当前时间</param>
    public void Start(PickListRow target, double scale, long now)
    {
        _pendingClicks = target.Offset;
        _isArriving = false;
        _targetY = target.PickRect.Y;
        _tolerance = Math.Max(1, (int)(PickListLayout.RowPitch * scale / 12));
        _attempts++;
        _retryTime = now + RetryCooldown;
    }

    /// <summary>
    /// 按下拾取键后调用，清除滚动次数
    /// </summary>
    public void OnPicked()
    {
        _attempts = 0;
    }

    /// <summary>
    /// F 键消失时调用，清除全部进度
    /// </summary>
    /// <returns>F 键是否在滚动过程中消失</returns>
    public bool OnPickKeyLost()
    {
        var wasScrolling = IsScrolling;
        Reset();
        return wasScrolling;
    }

    /// <summary>
    /// 恢复到初始状态
    /// </summary>
    public void Reset()
    {
        _pendingClicks = 0;
        _isArriving = false;
        _attempts = 0;
        _lastScan = null;
    }
}
