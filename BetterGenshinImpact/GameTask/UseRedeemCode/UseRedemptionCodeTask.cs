using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.BgiVision;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;
using Rect = OpenCvSharp.Rect;

namespace BetterGenshinImpact.GameTask.UseRedeemCode;

/// <summary>
/// 自动使用兑换码：打开设置中的兑换界面，逐个粘贴兑换码并识别兑换结果。
/// </summary>
[SoloTaskInfo(TaskId, "自动使用兑换码", Group = "工具", Order = 420)]
public class UseRedemptionCodeTask : ISoloTask<UseRedemptionCodeParam, UseRedemptionCodeData>
{
    /// <summary>
    /// 任务标识。
    /// </summary>
    public const string TaskId = "redeem_code";

    /// <summary>
    /// 原因码：有兑换码被游戏拒绝（过期、错误或已被使用）。
    /// </summary>
    public const string CodeRejectedReason = "redeem_code_rejected";

    /// <summary>
    /// 点击“兑换”后等待游戏给出结果的最长时间（毫秒）。结果要等服务器返回，网络较慢时会超过 1 秒。
    /// </summary>
    private const int ResultTimeout = 6000;

    /// <summary>
    /// 两次兑换之间的间隔（毫秒），游戏限制了兑换频率；同时保证上一个兑换码的提示已经消失。
    /// </summary>
    private const int RedeemInterval = 5100;

    private static readonly ILogger _logger = App.GetLogger<UseRedemptionCodeTask>();

    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 本次运行要使用的兑换码，在 RunAsync 开头由参数转换得到
    /// </summary>
    private List<RedeemCode> _list = [];

    /// <summary>
    /// 游戏提示文字与兑换结果的对应关系，按游戏语言取得
    /// </summary>
    private readonly string _gameLanguage;
    private readonly IReadOnlyDictionary<string, RedeemCodeStatus> _resultTexts;

    /// <summary>
    /// 创建自动使用兑换码任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根，用于取得游戏语言</param>
    public UseRedemptionCodeTask(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _gameLanguage = config.OtherConfig.GameCultureInfoName;
        _resultTexts = GetResultTexts(_gameLanguage);
    }

    /// <summary>
    /// 依次使用参数中的兑换码，并按游戏返回的兑换结果汇总任务结果。
    /// </summary>
    /// <param name="param">兑换码参数</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>全部兑换成功返回 Success；部分成功返回 Partial；全部失败或未进入兑换界面返回 Failed。</returns>
    public async Task<SoloTaskResult<UseRedemptionCodeData>> RunAsync(UseRedemptionCodeParam param, CancellationToken ct)
    {
        // 文本兑换码转换为内部模型，忽略空白项
        _list = (param.Codes ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => new RedeemCode(code.Trim(), null))
            .ToList();
        if (_list.Count == 0)
        {
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, "没有可使用的兑换码");
        }

        InitLog(_list);

        // 记录每个兑换码的兑换结果，用于最终汇总
        var data = new UseRedemptionCodeData();
        try
        {
            Rect captureRect = _runtime.SystemInfo.ScaleMax1080PCaptureRect;

            await new ReturnMainUiTask(_runtime).Start(ct);

            var page = new BvPage(_runtime, ct);

            _logger.LogInformation("使用兑换码: {Msg}", "打开设置");
            // 按ESC键打开菜单
            page.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
            // 等待ESC后菜单出现
            await page.Locator(new BvImage(_runtime, "UseRedeemCode:esc_return_button.png")).WaitFor();
            // 点击设置按钮
            page.Click(45, 825);
            await page.Wait(1000);

            // 点击账户
            _logger.LogInformation("使用兑换码: {Msg}", "点击账户 —— 前往兑换");
            await page.GetByText(GameTextService.Instance.Get(GameTextKeys.RedeemCode.AccountTab, _gameLanguage)).WithRoi(captureRect.CutLeft(0.2)).Click();
            await page.Wait(300);

            // 点击前往兑换
            await page.GetByText(GameTextService.Instance.Get(GameTextKeys.RedeemCode.RedeemNow, _gameLanguage)).WithRoi(captureRect.CutRight(0.3)).Click();

            // 等待兑换码输入框出现
            await page.GetByText(GameTextService.Instance.Get(GameTextKeys.RedeemCode.RedeemRewardTitle, _gameLanguage)).WaitFor();

            // 逐个使用兑换码
            for (var i = 0; i < _list.Count; i++)
            {
                if (i > 0)
                {
                    await page.Wait(RedeemInterval);
                }

                data.Results.Add(await UseRedeemCode(_list[i], page));
            }
        }
        catch (TimeoutException ex)
        {
            // 识别元素超时说明没有进入预期界面；取消和运行环境停止不在此处捕获，继续向上抛出
            _logger.LogError("使用兑换码时发生错误: {Message}", ex.Message);
            _logger.LogDebug(ex, "使用兑换码时发生错误");
            var succeeded = data.Results.Count(result => result.Status == RedeemCodeStatus.Succeeded);
            return new SoloTaskResult<UseRedemptionCodeData>(SoloTaskResultKind.Failed,
                $"使用兑换码时未识别到目标界面（已兑换成功 {succeeded} 个）：{ex.Message}",
                SoloTaskReasons.PageNotReached, data);
        }
        finally
        {
            // 清空剪贴板
            UIDispatcherHelper.Invoke(Clipboard.Clear);
            // 返回主界面
            await new ReturnMainUiTask(_runtime).Start(ct);
        }

        return Summarize(data);
    }

    /// <summary>
    /// 按每个兑换码的结果汇总任务结果。
    /// </summary>
    /// <param name="data">全部兑换码的结果</param>
    /// <returns>全部成功返回 Success，部分成功返回 Partial，全部未成功返回 Failed</returns>
    internal static SoloTaskResult<UseRedemptionCodeData> Summarize(UseRedemptionCodeData data)
    {
        var rejected = data.Results.Where(result => result.Status != RedeemCodeStatus.Succeeded).ToList();
        var successCount = data.Results.Count - rejected.Count;
        if (rejected.Count == 0)
        {
            return SoloTaskResult.Success(data, $"{successCount} 个兑换码全部兑换成功");
        }

        var rejectedText = string.Join("、", rejected.Select(result => $"{result.Code}（{result.GetStatusText()}）"));
        return new SoloTaskResult<UseRedemptionCodeData>(
            successCount == 0 ? SoloTaskResultKind.Failed : SoloTaskResultKind.Partial,
            $"兑换成功 {successCount} 个，未成功 {rejected.Count} 个：{rejectedText}",
            CodeRejectedReason, data);
    }

    /// <summary>
    /// 在兑换界面使用一个兑换码
    /// </summary>
    /// <param name="redeemCode">要使用的兑换码</param>
    /// <param name="page">当前运行环境的页面操作对象</param>
    /// <returns>兑换结果；只有出现“兑换成功”弹窗才算成功</returns>
    private async Task<RedeemCodeResult> UseRedeemCode(RedeemCode redeemCode, BvPage page)
    {
        Rect captureRect = _runtime.SystemInfo.ScaleMax1080PCaptureRect;
        
        _logger.LogInformation("输入兑换码: {Code}", redeemCode.Code);
        // 将要输入的文本复制到剪贴板
        UIDispatcherHelper.Invoke(() => Clipboard.SetDataObject(redeemCode.Code));
        // 粘贴兑换码
        await page.GetByText(GameTextService.Instance.Get(GameTextKeys.RedeemCode.Paste, _gameLanguage)).WithRoi(captureRect.CutRight(0.5)).Click();
        // 点击兑换
        await page.Locator(ElementRecognition.Get("BtnWhiteConfirm", _runtime.SystemInfo)).Click();

        // 等待“兑换成功”弹窗或失败提示
        var result = new RedeemCodeResult(redeemCode.Code, await WaitForStatusAsync(page));
        if (result.Status == RedeemCodeStatus.Succeeded)
        {
            _logger.LogInformation("兑换码 {Code} 兑换成功", redeemCode.Code);
            // 点击确认
            await page.Locator(ElementRecognition.Get("BtnBlackConfirm", _runtime.SystemInfo)).Click();
            await page.Wait(500);
            return result;
        }

        _logger.LogWarning("兑换码 {Code} 未兑换成功：{Status}", redeemCode.Code, result.GetStatusText());
        // 点击清除
        await page.GetByText(GameTextService.Instance.Get(GameTextKeys.RedeemCode.Clear, _gameLanguage)).WithRoi(captureRect.CutRight(0.5)).Click();
        return result;
    }

    /// <summary>
    /// 等待游戏给出兑换结果
    /// </summary>
    /// <param name="page">当前运行环境的页面操作对象</param>
    /// <returns>识别到的结果；超时没有出现已知提示时返回 Unknown</returns>
    private async Task<RedeemCodeStatus> WaitForStatusAsync(BvPage page)
    {
        try
        {
            // 只捕获超时；取消需要继续向上抛出，因此不使用 TryWaitFor
            var regions = await page.GetByAnyText(_resultTexts.Keys.ToList()).WaitFor(ResultTimeout);
            return ParseStatus(regions.Select(region => region.Text), _resultTexts);
        }
        catch (TimeoutException)
        {
            return RedeemCodeStatus.Unknown;
        }
    }

    /// <summary>
    /// 由识别到的文字判断兑换结果
    /// </summary>
    /// <param name="texts">界面上识别到的文字</param>
    /// <param name="resultTexts">提示文字与结果的对应关系</param>
    /// <returns>兑换结果；没有已知提示时返回 Unknown</returns>
    internal static RedeemCodeStatus ParseStatus(IEnumerable<string> texts,
        IReadOnlyDictionary<string, RedeemCodeStatus> resultTexts)
    {
        // Unknown 是枚举默认值，没有匹配项时 FirstOrDefault 即返回它
        return texts
            .SelectMany(text => resultTexts.Where(pair => text.Contains(pair.Key, StringComparison.Ordinal)))
            .Select(pair => pair.Value)
            .FirstOrDefault();
    }

    /// <summary>
    /// 取得指定游戏语言下的提示文字与兑换结果的对应关系
    /// </summary>
    /// <param name="gameLanguage">游戏语言</param>
    /// <returns>提示文字到兑换结果的映射</returns>
    internal static IReadOnlyDictionary<string, RedeemCodeStatus> GetResultTexts(string gameLanguage)
    {
        return new Dictionary<string, RedeemCodeStatus>
        {
            [GameTextService.Instance.Get(GameTextKeys.RedeemCode.Succeeded, gameLanguage)] = RedeemCodeStatus.Succeeded,
            [GameTextService.Instance.Get(GameTextKeys.RedeemCode.Used, gameLanguage)] = RedeemCodeStatus.Used,
            [GameTextService.Instance.Get(GameTextKeys.RedeemCode.Expired, gameLanguage)] = RedeemCodeStatus.Expired,
            [GameTextService.Instance.Get(GameTextKeys.RedeemCode.Invalid, gameLanguage)] = RedeemCodeStatus.Invalid,
            [GameTextService.Instance.Get(GameTextKeys.RedeemCode.NotOpen, gameLanguage)] = RedeemCodeStatus.NotOpen
        };
    }

    private static void InitLog(List<RedeemCode> list)
    {
        _logger.LogInformation("开始使用兑换码:");
        foreach (var redeemCode in list)
        {
            if (string.IsNullOrEmpty(redeemCode.Items))
            {
                _logger.LogInformation("{Code}", redeemCode.Code);
            }
            else
            {
                _logger.LogInformation("{Code} - {Msg}", redeemCode.Code, redeemCode.Items);
            }
        }
    }
}
