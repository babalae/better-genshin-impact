using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.SoloTask;

namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>同一帧的识别结果。仅为当前画面实际找到的交互键和确认按钮提供操作。</summary>
internal readonly record struct DomainEntryFrame(
    bool MenuTitle = false,
    bool SinglePlayer = false,
    bool Party = false,
    bool Start = false,
    bool ResinPrompt = false,
    bool InDomain = false,
    Func<Task>? Interact = null,
    Action? Confirm = null);

/// <summary>从秘境门口、入口菜单或队伍页开始，按画面推进，避免相邻页面的确认操作互相穿透。</summary>
internal static class DomainEntryFlow
{
    /// <summary>每次输入后先等待画面刷新。未确认下一页时不重复发送上一步的输入。</summary>
    internal static async Task RunAsync(bool training, Func<bool, DomainEntryFrame> capture,
        Func<Task> selectLevel, Func<Task<bool>> switchParty, Func<int, CancellationToken, Task> delay,
        CancellationToken ct)
    {
        // 入口和按钮等待 20 次，切队确认或开始挑战触发的载入均沿用秘境提示的 40 次检测。
        const int pageAttempts = 20;
        const int loadingAttempts = 40;

        // 切队前无需检查秘境内的图标和提示，切队后不再寻找门口交互。
        var checkDomain = false;

        // 培养指南需要先在菜单选择难度，不能以单人挑战按钮作为解锁条件。
        bool MenuReady(DomainEntryFrame f) => f.Party || (training ? f.MenuTitle : f.SinglePlayer);
        var frame = await WaitFor(f => f.Party || f.MenuTitle || f.SinglePlayer || (!f.Start && f.Interact != null),
            "未识别到秘境入口或交互提示");
        if (!MenuReady(frame))
        {
            if (!frame.MenuTitle && !frame.SinglePlayer && frame.Interact != null)
            {
                await frame.Interact();
            }

            frame = await WaitFor(MenuReady, "未确认秘境入口菜单", waitFirst: true);
        }

        if (frame.Party && training)
        {
            throw Failed("未在秘境入口选择培养任务的关卡，停止挑战");
        }

        if (!frame.Party)
        {
            // 培养选关、周日和限时奖励选择都可能改变画面，必须重新识别后才能点击。
            await selectLevel();
            frame = await WaitFor(f => f.Party || (f.SinglePlayer && !f.Start && f.Confirm != null),
                "未找到单人挑战按钮");
            if (!frame.Party)
            {
                frame.Confirm!();
                await delay(1000, ct);
            }
        }

        // 队伍图标可能先于按钮出现，连续确认队伍页后再切队。等待期间不再点击单人挑战。
        var partySeen = frame.Party;
        await WaitFor(f =>
        {
            var stable = partySeen && f.Party;
            partySeen = f.Party;
            return stable;
        }, "未进入队伍选择界面", waitFirst: partySeen);
        var switched = await switchParty();
        ct.ThrowIfCancellationRequested();
        if (!switched)
        {
            throw Failed("未能切换至指定队伍，停止挑战");
        }

        // 切队的白色确认可能已触发载入。只在队伍页明确出现“开始挑战”时点击一次。
        checkDomain = true;
        var missingStart = 0;
        frame = await WaitFor(f =>
        {
            if (f.InDomain || (f.Party && f.Start && f.Confirm != null)) return true;
            // 仍在队伍页时按按钮超时处理，空白转场帧不占用按钮的重试次数。
            if (f.Party && ++missingStart >= pageAttempts) throw Failed("未找到开始挑战按钮");
            return false;
        }, "切换队伍后未确认进入秘境", attempts: loadingAttempts);
        if (!frame.InDomain)
        {
            frame.Confirm!();
            await delay(1000, ct);
            // 转场空白或单帧漏识别不能证明已进本。
            await WaitFor(f => f.InDomain, "点击开始挑战后未确认进入秘境", attempts: loadingAttempts);
        }

        // 识别耗时另计。取消和树脂提示优先于当前页按钮。
        async Task<DomainEntryFrame> WaitFor(Func<DomainEntryFrame, bool> ready, string failure,
            bool waitFirst = false, int attempts = pageAttempts)
        {
            for (var i = 0; i < attempts; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (waitFirst || i > 0) await delay(500, ct);
                ct.ThrowIfCancellationRequested();
                var current = capture(checkDomain);
                ct.ThrowIfCancellationRequested();
                if (current.ResinPrompt)
                {
                    throw new SoloTaskAbortException(SoloTaskResult.Skipped(SoloTaskReasons.ResinExhausted, ResinUsageText.Skipped));
                }
                if (ready(current)) return current;
            }

            throw Failed(failure);
        }
    }

    /// <summary>缺少进入下一阶段的依据时，结束任务，不继续关闭提示或战斗。</summary>
    private static SoloTaskAbortException Failed(string message) =>
        new(SoloTaskResult.Failed(SoloTaskReasons.PageNotReached, message));
}
