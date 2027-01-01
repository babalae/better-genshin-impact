using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.UseRedeemCode;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;
using Microsoft.Extensions.Logging;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 领取兑换码与邮件：先使用当前账号还没用过的新兑换码，再领取邮件（兑换奖励也通过邮件发放）。
/// </summary>
[SoloTaskInfo(TaskId, "领取兑换码与邮件", Description = "自动使用新的兑换码，并领取全部邮件奖励。",
    Group = "日常奖励", Order = 110, OneDragonOrder = 1)]
public class ClaimRedeemCodeAndMailTask : ISoloTask<NoParam, ClaimRedeemCodeAndMailData>
{
    /// <summary>
    /// 任务标识。沿用原“领取邮件”的标识，已保存的计划无需修改就会使用本任务。
    /// </summary>
    public const string TaskId = "claim_mail";

    /// <summary>
    /// 原因码：兑换码阶段没有完成（下载失败、未识别到 UID 或界面异常），邮件仍会领取。
    /// </summary>
    public const string RedeemIncompleteReason = "redeem_code_incomplete";

    /// <summary>
    /// 兑换成功后，最多检查几次邮件。
    /// </summary>
    private const int MaxMailChecks = 3;

    /// <summary>
    /// 兑换成功后，每次检查邮件前的等待时间（毫秒）。奖励邮件不会立即送达。
    /// </summary>
    private const int MailArrivalDelay = 10000;

    /// <summary>
    /// 识别 UID 时最多截图的次数。
    /// </summary>
    private const int MaxUidReads = 6;

    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根，传给使用兑换码任务
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 兑换码动态的下载服务
    /// </summary>
    private readonly RedeemCodeFeedService _feedService;

    /// <summary>
    /// 各账号已处理兑换码的记录
    /// </summary>
    private readonly RedeemCodeRecordStore _recordStore = new();

    /// <summary>
    /// 创建领取兑换码与邮件任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="feedService">兑换码动态的下载服务</param>
    public ClaimRedeemCodeAndMailTask(GameRuntime runtime, AllConfig config, RedeemCodeFeedService feedService)
    {
        _runtime = runtime;
        _config = config;
        _feedService = feedService;
    }

    /// <summary>
    /// 依次使用新兑换码、领取邮件。兑换码阶段失败不影响领取邮件。
    /// </summary>
    /// <param name="param">空参数</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>兑换码阶段没有完成时返回 Partial；其余情况以邮件领取结果为准</returns>
    public async Task<SoloTaskResult<ClaimRedeemCodeAndMailData>> RunAsync(NoParam param, CancellationToken ct)
    {
        // 1. 使用新兑换码
        var redeem = await TryRedeemAsync(ct);

        // 2. 领取邮件
        var hasRedeemed = redeem.Results.Any(result => result.Status == RedeemCodeStatus.Succeeded);
        var mail = await ClaimMailAsync(hasRedeemed, ct);

        // 3. 合并两个阶段的结果
        return Combine(redeem, mail);
    }

    /// <summary>
    /// 执行兑换码阶段，把异常转换为未完成的结果。取消和运行环境停止继续向上抛出。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>兑换码阶段的结果</returns>
    private async Task<RedeemStage> TryRedeemAsync(CancellationToken ct)
    {
        try
        {
            return await RedeemNewCodesAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not NormalEndException)
        {
            Logger.LogWarning("兑换码：处理失败，继续领取邮件。{Message}", e.Message);
            Logger.LogDebug(e, "兑换码处理失败");
            return new RedeemStage([], $"兑换码处理失败：{e.Message}", false);
        }
    }

    /// <summary>
    /// 下载兑换码，排除过期、其他服务器和已处理过的，再逐个使用。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>兑换码阶段的结果</returns>
    private async Task<RedeemStage> RedeemNewCodesAsync(CancellationToken ct)
    {
        // 1. 两个服务器都没有有效兑换码时，不需要识别 UID
        var feeds = await _feedService.GetFeedsAsync(ct);
        var codesByServer = Enum.GetValues<RedeemCodeServerType>()
            .ToDictionary(server => server, server => RedeemCodeFeedService.GetValidCodes(feeds, server, DateTime.Today));
        if (codesByServer.Values.All(codes => codes.Count == 0))
        {
            Logger.LogInformation("兑换码：{Text}", "当前没有有效的兑换码");
            return new RedeemStage([], "没有有效的兑换码", true);
        }

        // 2. UID 决定使用哪个服务器的兑换码，以及哪些已经处理过
        await new ReturnMainUiTask(_runtime).Start(ct);
        if (await ReadUidAsync(ct) is not { } uid)
        {
            Logger.LogWarning("兑换码：{Text}", "未识别到 UID，本次不使用兑换码");
            return new RedeemStage([], "未识别到 UID，没有使用兑换码", false);
        }

        var newCodes = codesByServer[RedeemCodeFeedService.GetServerTypeByUid(uid)].Except(_recordStore.Load(uid)).ToList();
        if (newCodes.Count == 0)
        {
            Logger.LogInformation("兑换码：{Text}", "没有新的兑换码");
            return new RedeemStage([], "没有新的兑换码", true);
        }

        // 3. 使用兑换码；中途失败时，已有定局的兑换码同样写入记录
        var result = await new UseRedemptionCodeTask(_runtime, _config)
            .RunAsync(new UseRedemptionCodeParam { Codes = newCodes }, ct);
        var results = result.Data?.Results ?? [];
        _recordStore.Add(uid, results.Where(item => item.IsFinal()).Select(item => item.Code));

        // 已使用、已过期等属于正常情况；没有识别到结果或没有进入兑换界面才算未完成
        var isComplete = results.Count == newCodes.Count && results.All(item => item.Status != RedeemCodeStatus.Unknown);
        return new RedeemStage(results, result.Message, isComplete);
    }

    /// <summary>
    /// 在主界面识别 UID，连续两次结果相同才采用，避免识别错误时用错记录。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>UID；没有稳定识别到时返回 null</returns>
    private async Task<int?> ReadUidAsync(CancellationToken ct)
    {
        var previous = 0;
        for (var i = 0; i < MaxUidReads; i++)
        {
            await _runtime.Delay(300, ct);
            var uid = Bv.Uid(_runtime);
            // UID 为 9 或 10 位，位数不足说明没有识别完整
            if (uid >= 100_000_000 && uid == previous)
            {
                return uid;
            }

            previous = uid;
        }

        return null;
    }

    /// <summary>
    /// 领取邮件。刚兑换成功时先等待奖励邮件送达，没有领取到则再检查几次。
    /// 如果先领取到的是其他邮件，迟到的兑换奖励会在下次运行时领取。
    /// </summary>
    /// <param name="hasRedeemed">本次是否有兑换码兑换成功</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>最后一次领取邮件的结果</returns>
    private async Task<SoloTaskResult<ClaimMailRewardsData>> ClaimMailAsync(bool hasRedeemed, CancellationToken ct)
    {
        var mailTask = new ClaimMailRewardsTask(_runtime);
        if (!hasRedeemed)
        {
            return await mailTask.RunAsync(NoParam.Instance, ct);
        }

        for (var i = 1;; i++)
        {
            Logger.LogInformation("邮件：等待兑换奖励送达（{Index}/{Count}）", i, MaxMailChecks);
            await _runtime.Delay(MailArrivalDelay, ct);
            var result = await mailTask.RunAsync(NoParam.Instance, ct);
            if (result.Data?.Claimed == true || i >= MaxMailChecks)
            {
                return result;
            }
        }
    }

    /// <summary>
    /// 合并兑换码和邮件两个阶段的结果。
    /// </summary>
    /// <param name="redeem">兑换码阶段的结果</param>
    /// <param name="mail">邮件阶段的结果</param>
    /// <returns>任务结果</returns>
    internal static SoloTaskResult<ClaimRedeemCodeAndMailData> Combine(RedeemStage redeem,
        SoloTaskResult<ClaimMailRewardsData> mail)
    {
        var data = new ClaimRedeemCodeAndMailData
        {
            RedeemCodes = redeem.Results,
            Claimed = mail.Data?.Claimed ?? false,
            Rewards = mail.Data?.Rewards ?? new RewardSummary()
        };
        var message = $"{redeem.Message}；{mail.Message}";
        return redeem.IsComplete
            ? new SoloTaskResult<ClaimRedeemCodeAndMailData>(mail.Kind, message, mail.ReasonCode, data)
            : new SoloTaskResult<ClaimRedeemCodeAndMailData>(SoloTaskResultKind.Partial, message, RedeemIncompleteReason, data);
    }

    /// <summary>
    /// 兑换码阶段的结果。
    /// </summary>
    /// <param name="Results">本次尝试的兑换码及其结果</param>
    /// <param name="Message">结果摘要</param>
    /// <param name="IsComplete">是否正常完成；没有新兑换码也算完成</param>
    internal sealed record RedeemStage(List<RedeemCodeResult> Results, string Message, bool IsComplete);
}
