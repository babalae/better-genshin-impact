using System;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>拖动尝试、有效推进和连续预测各自计数；只有重新锚定或变焦后才扩展本轮上限。</summary>
internal sealed class DragProgress
{
    private readonly int _configuredAttempts;
    private int _attemptLimit;
    private int _effectiveLimit;
    private int _plannedEnd;
    private int _blindBudget;

    public DragProgress(int plannedSegments, int configuredAttempts)
    {
        _configuredAttempts = configuredAttempts;
        Refresh(plannedSegments);
    }

    public int AttemptIter { get; private set; }
    public int EffectiveDragCount { get; private set; }
    public int BlindDragCount { get; private set; }
    public int RemainingBlindBudget => _blindBudget - BlindDragCount;
    public bool IsExhausted => AttemptIter >= _attemptLimit || EffectiveDragCount >= _effectiveLimit;
    public bool CanUseBlindDrag => RemainingBlindBudget > 0;

    public int BeginAttempt() => AttemptIter++;

    public void Refresh(int plannedSegments)
    {
        int effectiveLimit = Math.Max(7, plannedSegments + 4);
        _effectiveLimit = EffectiveDragCount + effectiveLimit;
        _attemptLimit = AttemptIter + Math.Max(_configuredAttempts, effectiveLimit + 4);
        _plannedEnd = EffectiveDragCount + plannedSegments;
        MarkVerified();
    }

    public void Apply(DragStepOutcome outcome)
    {
        if (outcome.ZeroMoveDetected || !outcome.Succeeded)
        {
            return;
        }

        EffectiveDragCount++;
        if (outcome.UsedDeadReckon)
        {
            BlindDragCount++;
        }
        else if (!outcome.SkippedLocateBeforePostZoom)
        {
            MarkVerified();
        }
    }

    public void MarkVerified()
    {
        BlindDragCount = 0;
        _blindBudget = Math.Max(0, _plannedEnd - EffectiveDragCount - 1);
    }
}
