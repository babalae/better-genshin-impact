using OpenCvSharp;
using System;

namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>
/// 单次石化古树接近决策指令。
/// </summary>
/// <param name="Strafe">横移方向：-1 向左，0 不横移，+1 向右。</param>
/// <param name="IsDodge">是否触发纯横移绕障。</param>
/// <param name="DodgeCount">当前已触发的绕障总次数。</param>
/// <param name="DodgeDurationMs">触发绕障时的横移时长（毫秒）；未触发时为 0。</param>
internal readonly record struct TreeApproachCommand(int Strafe, bool IsDodge, int DodgeCount, int DodgeDurationMs);

/// <summary>
/// 石化古树接近阶段的纯逻辑决策器：基于水平偏移做迟滞纠偏，基于未横向裁切宽度高水位做失速与扩幅交替绕障。
/// </summary>
internal sealed class PetrifiedTreeApproachTracker
{
    /// <summary>进入横向纠偏的归一化中心偏移阈值（1080p 下约 ±154px）。</summary>
    private const double EnterAlignOffsetRatio = 0.08;

    /// <summary>退出横向纠偏的归一化中心偏移迟滞回差（1080p 下约 ±77px）。</summary>
    private const double ExitAlignOffsetRatio = 0.04;

    /// <summary>认定确实在靠近古树的最小宽度高水位增长比例（5%）。</summary>
    private const double WidthGrowthRatio = 1.05;

    /// <summary>连续无靠近进展或持续丢树时触发绕障的等待时长（毫秒）。</summary>
    private const long StallOrMissingDodgeMs = 4_000;

    /// <summary>绕障结束后的直行越障保护窗（毫秒），期间抑制纠偏以免被立刻拉回障碍正面。</summary>
    private const long PostDodgeForwardMs = 900;

    /// <summary>判定古树框贴近左右边缘的容差像素。</summary>
    private const int EdgeMarginPx = 4;

    /// <summary>扩幅交替扫掠的横移时长序列（毫秒），数组长度即为最大绕障次数。</summary>
    private static readonly int[] DodgeDurationsMs = [700, 1400, 1800, 2400];

    private int _currentStrafe;
    private int _dodgeCount;
    private int _nextDodgeDir = -1;
    private double? _baselineWidthRatio;
    private long _lastProgressMs;
    private long _suppressAlignUntilMs;

    /// <summary>
    /// 根据当前耗时与古树检测框计算本轮横移或绕障指令。
    /// </summary>
    public TreeApproachCommand Update(long elapsedMs, Rect tree, int frameWidth)
    {
        var suppressAlign = elapsedMs < _suppressAlignUntilMs;

        if (tree != default && tree.Width > 0 && frameWidth > 0)
        {
            var offsetRatio = (tree.X + tree.Width / 2.0 - frameWidth / 2.0) / frameWidth;
            var isHorizontalClipped = tree.X <= EdgeMarginPx || tree.X + tree.Width >= frameWidth - EdgeMarginPx;

            if (suppressAlign)
            {
                _currentStrafe = 0;
            }
            else
            {
                if (Math.Abs(offsetRatio) >= EnterAlignOffsetRatio)
                {
                    _currentStrafe = offsetRatio < 0 ? -1 : 1;
                }
                else if (Math.Abs(offsetRatio) <= ExitAlignOffsetRatio)
                {
                    _currentStrafe = 0;
                }

                // 仅在首次绕障前根据偏移确定起步方向；进入绕障序列后严格左右交替
                if (_dodgeCount == 0 && _currentStrafe != 0)
                {
                    _nextDodgeDir = _currentStrafe;
                }
            }

            // 仅采用未横向裁切的宽度高水位评估进展（兼容仅底边贴边场景，加极小容差防浮点误差）
            if (!isHorizontalClipped)
            {
                var widthRatio = tree.Width / (double)frameWidth;
                if (_baselineWidthRatio is null)
                {
                    // 首次见框仅建立基线，不重置失速计时，避免延迟闪框拉长等待窗口
                    _baselineWidthRatio = widthRatio;
                }
                else if (widthRatio + 1e-9 >= _baselineWidthRatio.Value * WidthGrowthRatio)
                {
                    _baselineWidthRatio = widthRatio;
                    _lastProgressMs = elapsedMs;
                }
            }
        }
        else
        {
            // 暂未检测到古树（如近距或上楼梯贴顶出框）：松开侧移，保持直走等待交互键
            _currentStrafe = 0;
        }

        if (!suppressAlign &&
            _dodgeCount < DodgeDurationsMs.Length &&
            elapsedMs - _lastProgressMs >= StallOrMissingDodgeMs)
        {
            var durationMs = DodgeDurationsMs[_dodgeCount++];
            var dir = _nextDodgeDir == 0 ? -1 : _nextDodgeDir;
            _nextDodgeDir = -dir;
            _currentStrafe = 0;
            return new TreeApproachCommand(dir, IsDodge: true, _dodgeCount, durationMs);
        }

        return new TreeApproachCommand(_currentStrafe, IsDodge: false, _dodgeCount, 0);
    }

    /// <summary>
    /// 绕障横移结束后重置宽度基线与计时，并开启直行越障窗。
    /// </summary>
    public void OnDodgeCompleted(long elapsedMs)
    {
        _baselineWidthRatio = null;
        _lastProgressMs = elapsedMs;
        _suppressAlignUntilMs = elapsedMs + PostDodgeForwardMs;
    }
}
