using BetterGenshinImpact.Core.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 领取邮件奖励
/// </summary>
[SoloTaskInfo(TaskId, "领取邮件", Group = "日常奖励", Order = 110, OneDragonOrder = 1)]
public class ClaimMailRewardsTask : ISoloTask<NoParam, ClaimMailRewardsData>
{
    /// <summary>
    /// 任务标识。
    /// </summary>
    public const string TaskId = "claim_mail";

    /// <summary>
    /// 点击“全部领取”后检查“获得”弹窗的最多次数。
    /// </summary>
    private const int MaxRewardPopupChecks = 15;

    /// <summary>
    /// 两次检查“获得”弹窗之间的间隔（毫秒）。
    /// </summary>
    private const int RewardPopupCheckInterval = 300;

    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 返回主界面子任务
    /// </summary>
    private readonly ReturnMainUiTask _returnMainUiTask;

    /// <summary>
    /// 创建领取邮件奖励任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    public ClaimMailRewardsTask(GameRuntime runtime)
    {
        _runtime = runtime;
        _returnMainUiTask = new ReturnMainUiTask(runtime);
    }

    /// <summary>
    /// 打开派蒙菜单进入邮件页并点击“全部领取”，识别领取到的物品，结束后返回主界面。
    /// 识别或操作异常直接向外抛出，由调用方决定是否吞掉。
    /// </summary>
    /// <param name="param">空参数</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>确认领取到附件时返回 Succeeded 并附带物品；没有邮件或没有出现“获得”弹窗时返回 Unverified</returns>
    public async Task<SoloTaskResult<ClaimMailRewardsData>> RunAsync(NoParam param, CancellationToken ct)
    {
        await _returnMainUiTask.Start(ct);

        await _runtime.Delay(200, ct);

        InputHub.Background.SimulateAction(GIActions.OpenPaimonMenu); // ESC 

        await _runtime.Delay(1300, ct);

        var result = await ClaimAllAsync(ct);

        // 关闭
        await _returnMainUiTask.Start(ct);
        return result;
    }

    /// <summary>
    /// 在派蒙菜单中进入邮件页，点击“全部领取”并读取领取结果。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>领取结果</returns>
    private async Task<SoloTaskResult<ClaimMailRewardsData>> ClaimAllAsync(CancellationToken ct)
    {
        // 1. 邮件图标带红点时才有未处理的邮件
        using var ra = _runtime.CaptureToRectArea();
        var mailIcon = ra.Find(ElementRecognition.Get("EscMailReward", ra));
        if (!mailIcon.IsExist())
        {
            Logger.LogInformation("邮件：{Text}", "没有邮件奖励");
            return SoloTaskResult.Unverified(new ClaimMailRewardsData(), "没有邮件奖励。");
        }

        mailIcon.Click();
        await _runtime.Delay(1000, ct);

        // 2. 点击“全部领取”
        using var claimArea = _runtime.CaptureToRectArea();
        var claimAll = claimArea.Find(ElementRecognition.Get("Collect", claimArea));
        if (!claimAll.IsExist())
        {
            return SoloTaskResult.Unverified(new ClaimMailRewardsData(), "已打开邮件页，但未找到全部领取按钮。");
        }

        claimAll.Click();
        Logger.LogInformation("邮件：{Text}", "全部领取");

        // 3. 出现“获得”弹窗才说明领取到了附件
        if (!await WaitForRewardPopupAsync(ct))
        {
            Logger.LogInformation("邮件：{Text}", "未出现获得物品的弹窗，可能没有可领取的附件");
            return SoloTaskResult.Unverified(new ClaimMailRewardsData(), "已点击邮件全部领取，但未出现获得物品的弹窗，可能没有可领取的附件。");
        }

        // 4. 识别弹窗中的物品，然后关闭弹窗
        var rewards = RecognizeRewards();
        InputHub.Background.Keyboard.KeyPress(User32.VK.VK_ESCAPE); // ESC 
        await _runtime.Delay(300, ct);

        var data = new ClaimMailRewardsData { Claimed = true, Rewards = RewardSummary.From(rewards) };
        if (rewards.Count == 0)
        {
            Logger.LogWarning("邮件：已领取，但未识别到具体物品");
            return SoloTaskResult.Success(data, "已领取邮件奖励，但未识别到具体物品。");
        }

        var rewardText = string.Join("，", rewards.Select(pair => $"{pair.Key} ×{pair.Value}"));
        Logger.LogInformation("邮件：已领取 {Rewards}", rewardText);
        return SoloTaskResult.Success(data, $"已领取邮件奖励：{rewardText}。");
    }

    /// <summary>
    /// 等待领取后的“获得”弹窗，以弹窗底部的“点击空白区域继续”为准。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>弹窗出现时返回 true；超时返回 false</returns>
    private async Task<bool> WaitForRewardPopupAsync(CancellationToken ct)
    {
        for (var i = 0; i < MaxRewardPopupChecks; i++)
        {
            await _runtime.Delay(RewardPopupCheckInterval, ct);

            using var capture = _runtime.CaptureToRectArea();
            using var continueTip = capture.Find(RecognitionAssets.Get("QuickClaimReward", "ClickBlankContinue", capture));
            if (continueTip.IsExist())
            {
                // 等待卡片的出现动画结束
                await _runtime.Delay(500, ct);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 识别“获得”弹窗中的物品。附件此时已经到账，识别失败只记录日志，不影响领取结果。
    /// </summary>
    /// <returns>物品名称到数量的映射；识别失败时为空</returns>
    private Dictionary<string, int> RecognizeRewards()
    {
        try
        {
            return RewardResultRecognizer.Instance.RecognizeMultiPage(_runtime, cardBand: RewardResultRecognizer.MailCardBand);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Logger.LogWarning(e, "邮件：奖励识别失败");
            return [];
        }
    }
}
