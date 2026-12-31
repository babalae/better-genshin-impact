using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Script.Dependence;
using BetterGenshinImpact.GameTask.KeyMacro;
using BetterGenshinImpact.GameTask.KeyMacro.Script;
using BetterGenshinImpact.GameTask.Model.Area;
using System;
using System.Collections.Generic;
using System.Threading;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Operator;

/// <summary>
/// 在当前线程上依次执行一组键鼠动作，借用按键宏的执行器发送按键，结束时松开没有松开的键。每个对象只执行一次
/// </summary>
/// <param name="steps">已经检查过的动作</param>
/// <param name="moveTo">把真实鼠标移到 1920×1080 画面中的坐标，由运行环境换算实际分辨率</param>
/// <param name="dpiScale">相对移动的倍数，与脚本的 moveMouseBy 一致</param>
/// <param name="getInput">取得输入通道</param>
/// <param name="isBackground">是否为后台操作</param>
/// <param name="findInterruption">检查是否要中途停下，返回原因；为 null 时继续</param>
/// <param name="ct">取消令牌</param>
internal sealed class GameInputSequence(IReadOnlyList<GameInputStep> steps, Action<int, int> moveTo, double dpiScale, Func<IInputChannel> getInput, bool isBackground,
    Func<string?> findInterruption, CancellationToken ct)
{
    /// <summary>
    /// 相邻动作的间隔，也是最后一个动作之后的等待。游戏响应输入通常要 30～60 ms，间隔太短会丢失输入
    /// </summary>
    private const int StepIntervalMs = 50;

    /// <summary>
    /// 按键和点击默认按住的时间
    /// </summary>
    private const int DefaultHoldMs = 50;

    /// <summary>
    /// 移动鼠标后、按下鼠标键前的等待，让游戏处理光标位置
    /// </summary>
    private const int ClickAfterMoveMs = 30;

    /// <summary>
    /// 缓慢移动时每一小段的时间
    /// </summary>
    private const int MoveSliceMs = 10;

    /// <summary>
    /// 后台点击后、移回鼠标前的等待，与 <see cref="Region.BackgroundClick"/> 相同。太早移回时游戏可能还没有处理点击
    /// </summary>
    private const int RestoreCursorMs = 10;

    /// <summary>
    /// 滚轮每格之间的间隔
    /// </summary>
    private const int ScrollIntervalMs = 30;

    /// <summary>
    /// 发送按键并记录哪些没有松开
    /// </summary>
    /// <remarks>移动鼠标不经过它，所以不需要提供画面区域</remarks>
    private readonly KeyMacroExecutor _executor = new(() => null, getInput);

    /// <summary>
    /// 上一次移动到的坐标，缓慢移动时从这里开始；还没有移动过时为 null
    /// </summary>
    private (int X, int Y)? _position;

    /// <summary>
    /// 依次执行全部动作
    /// </summary>
    /// <param name="onReleaseError">松开按键失败时的回调</param>
    /// <exception cref="InvalidOperationException">中途停下</exception>
    public void Run(Action<Exception> onReleaseError)
    {
        try
        {
            for (var i = 0; i < steps.Count; i++)
            {
                // 执行前先检查一次，条件不满足时一个键也不发送
                if (!Wait(0) || !Perform(steps[i]) || !Wait(steps[i].Type == GameInputStepType.Wait ? 0 : StepIntervalMs))
                {
                    ct.ThrowIfCancellationRequested();
                    throw new InvalidOperationException($"{findInterruption() ?? "条件发生变化"}，在第 {i + 1} 个动作停下，按住的键已松开。");
                }
            }
        }
        finally
        {
            _executor.ReleaseAll(onReleaseError);
            PreciseDelay.ReleaseThreadTimer();
        }
    }

    /// <summary>
    /// 执行一个动作
    /// </summary>
    /// <returns>中途要停下时返回 false</returns>
    private bool Perform(GameInputStep step)
    {
        switch (step.Type)
        {
            case GameInputStepType.KeyPress:
                return Press(new KeyMacroStep { Kind = KeyMacroCommandKind.KeyDown, Key = step.ResolveKey() }, KeyMacroCommandKind.KeyUp, step.DurationMs);
            case GameInputStepType.KeyDown:
                return Send(new KeyMacroStep { Kind = KeyMacroCommandKind.KeyDown, Key = step.ResolveKey() });
            case GameInputStepType.KeyUp:
                return Send(new KeyMacroStep { Kind = KeyMacroCommandKind.KeyUp, Key = step.ResolveKey() });
            case GameInputStepType.Click when isBackground && step.X is not null:
                return ClickInBackground(step);
            case GameInputStepType.Click:
                return Click(step);
            case GameInputStepType.MouseDown:
                return MoveBeforeButton(step) && Send(new KeyMacroStep { Kind = KeyMacroCommandKind.MouseDown, Button = step.Button });
            case GameInputStepType.MouseUp:
                return MoveBeforeButton(step) && Send(new KeyMacroStep { Kind = KeyMacroCommandKind.MouseUp, Button = step.Button });
            case GameInputStepType.MoveTo:
                return MoveTo(step.X!.Value, step.Y!.Value, step.DurationMs ?? 0);
            case GameInputStepType.MoveBy:
                return MoveBy((int)((step.X ?? 0) * dpiScale), (int)((step.Y ?? 0) * dpiScale), step.DurationMs ?? 0);
            case GameInputStepType.Scroll:
                return Scroll(step.Amount!.Value);
            case GameInputStepType.Wait:
                return Wait(step.DurationMs!.Value);
            case GameInputStepType.Text:
                GlobalMethod.InputText(step.Text!);
                return true;
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step.Type, null);
        }
    }

    /// <summary>
    /// 发送一个不需要等待的动作
    /// </summary>
    private bool Send(KeyMacroStep step) => _executor.Execute(step, ct, CanContinue);

    /// <summary>
    /// 等待，期间检查是否要停下
    /// </summary>
    private bool Wait(int milliseconds) => PreciseDelay.Wait(milliseconds, ct, CanContinue);

    /// <summary>
    /// 是否可以继续
    /// </summary>
    private bool CanContinue() => findInterruption() is null;

    /// <summary>
    /// 按下、按住一段时间再松开；中途停下时由 <see cref="Run"/> 松开
    /// </summary>
    private bool Press(KeyMacroStep down, KeyMacroCommandKind up, int? holdMs) => Send(down) && Wait(holdMs ?? DefaultHoldMs) && Send(down with { Kind = up });

    /// <summary>
    /// 点击鼠标，带坐标时先移过去
    /// </summary>
    private bool Click(GameInputStep step) => MoveBeforeButton(step)
        && Press(new KeyMacroStep { Kind = KeyMacroCommandKind.MouseDown, Button = step.Button }, KeyMacroCommandKind.MouseUp, step.DurationMs);

    /// <summary>
    /// 鼠标按键动作带坐标时先移过去
    /// </summary>
    private bool MoveBeforeButton(GameInputStep step) => step.X is not { } x || step.Y is not { } y || MoveTo(x, y, 0) && Wait(ClickAfterMoveMs);

    /// <summary>
    /// 移动到坐标；有持续时间时从上一次的坐标开始，分成小段移动，游戏才能识别为拖动
    /// </summary>
    private bool MoveTo(int x, int y, int durationMs)
    {
        if (_position is { } start)
        {
            for (var elapsed = MoveSliceMs; elapsed < durationMs; elapsed += MoveSliceMs)
            {
                var progress = (double)elapsed / durationMs;
                moveTo(Interpolate(start.X, x, progress), Interpolate(start.Y, y, progress));
                if (!Wait(MoveSliceMs))
                {
                    return false;
                }
            }
        }

        _position = (x, y);
        moveTo(x, y);
        return true;
    }

    /// <summary>
    /// 相对移动；有持续时间时分成小段，各段之和与总距离一致
    /// </summary>
    private bool MoveBy(int x, int y, int durationMs)
    {
        var (movedX, movedY) = (0, 0);
        for (var elapsed = MoveSliceMs; elapsed < durationMs; elapsed += MoveSliceMs)
        {
            var progress = (double)elapsed / durationMs;
            var (nextX, nextY) = (Interpolate(0, x, progress), Interpolate(0, y, progress));
            if (!Send(new KeyMacroStep { Kind = KeyMacroCommandKind.MoveBy, X = nextX - movedX, Y = nextY - movedY }) || !Wait(MoveSliceMs))
            {
                return false;
            }

            (movedX, movedY) = (nextX, nextY);
        }

        return Send(new KeyMacroStep { Kind = KeyMacroCommandKind.MoveBy, X = x - movedX, Y = y - movedY });
    }

    /// <summary>
    /// 一格一格滚动，避免游戏只响应一次
    /// </summary>
    private bool Scroll(int amount)
    {
        for (var i = 0; i < Math.Abs(amount); i++)
        {
            if (!Send(new KeyMacroStep { Kind = KeyMacroCommandKind.Scroll, Amount = Math.Sign(amount) }) || !Wait(ScrollIntervalMs))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 带坐标的后台点击。游戏按真实光标判断点击的位置，所以先把光标移过去，点击后移回原处，做法与 <see cref="Region.BackgroundClick"/> 相同
    /// </summary>
    private bool ClickInBackground(GameInputStep step)
    {
        User32.GetCursorPos(out var cursor);
        try
        {
            return Click(step) && Wait(RestoreCursorMs);
        }
        finally
        {
            DesktopRegion.DesktopRegionMove(cursor.X, cursor.Y);
        }
    }

    /// <summary>
    /// 取两个值之间的位置
    /// </summary>
    private static int Interpolate(int from, int to, double progress) => (int)Math.Round(from + (to - from) * progress);
}
