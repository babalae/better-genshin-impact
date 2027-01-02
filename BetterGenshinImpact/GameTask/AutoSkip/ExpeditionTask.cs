using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.AutoSkip.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoSkip;

/// <summary>
/// 重新探索派遣
///
/// 必须在已经有探索派遣完成的情况下使用
///
/// 于 4.3 版本废弃
/// </summary>
[Obsolete]
public class ExpeditionTask
{
    private static readonly List<string> ExpeditionCharacterList = [];

    private int _expeditionCount = 0;

    /// <summary>
    /// 本次运行使用的运行环境，截图、等待与画面尺寸都只使用它
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根，由创建方传入
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 创建重新探索派遣任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    public ExpeditionTask(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _config = config;
    }

    public void Run(CaptureContent content)
    {
        InitConfig();
        var assetScale = _runtime.SystemInfo.AssetScale;
        ReExplorationGameArea(content);
        for (var i = 0; i <= 4; i++)
        {
            if (_expeditionCount >= 5)
            {
                // 最多派遣5人
                break;
            }
            else
            {
                content.CaptureRectArea
                    .Derive(new Rect((int)(110 * assetScale), (int)((145 + 70 * i) * assetScale),
                        (int)(60 * assetScale), (int)(33 * assetScale)))
                    .Click();
                _runtime.Sleep(500);
                ReExplorationGameArea(content);
            }
        }

        TaskControl.Logger.LogInformation("探索派遣：{Text}", "重新派遣完成");
        content.CaptureRectArea.DrawingBoard.ClearAll();
    }

    private void InitConfig()
    {
        var str = _config.AutoSkipConfig.AutoReExploreCharacter;
        if (!string.IsNullOrEmpty(str))
        {
            ExpeditionCharacterList.Clear();
            str = str.Replace("，", ",");
            str.Split(',').ToList().ForEach(x => ExpeditionCharacterList.Add(x.Trim()));
            _config.AutoSkipConfig.AutoReExploreCharacter =
                string.Join(",", ExpeditionCharacterList);
        }
    }

    private void ReExplorationGameArea(CaptureContent content)
    {
        var captureRect = _runtime.SystemInfo.CaptureAreaRect;
        var assetScale = _runtime.SystemInfo.AssetScale;

        var expeditionCompletedText = GameTextService.Instance.Get(GameTextKeys.Guild.ExpeditionCompleted);
        var claimText = GameTextService.Instance.Get(GameTextKeys.BattlePass.Claim);
        var selectCharacterText = GameTextService.Instance.Get(GameTextKeys.Guild.SelectCharacter);

        for (var i = 0; i < 5; i++)
        {
            var result = CaptureAndOcr(content,
                new Rect(0, 0, captureRect.Width - (int)(480 * assetScale), captureRect.Height));
            var rect = result.FindRectByText(expeditionCompletedText);
            // TODO i>1 的时候,可以通过关键词“探索派遣限制 4 / 5 ”判断是否已经派遣完成？
            if (rect != default)
            {
                // 点击探险完成下方的人物头像
                content.CaptureRectArea
                    .Derive(new Rect(rect.X, rect.Y + (int)(50 * assetScale), rect.Width, (int)(80 * assetScale)))
                    .Click();
                _runtime.Sleep(100);
                // 重新截图 找领取
                result = CaptureAndOcr(content);
                rect = result.FindRectByText(claimText);
                if (rect != default)
                {
                    using var ra = content.CaptureRectArea.Derive(rect);
                    ra.Click();
                    //TaskControl.Logger.LogInformation("探索派遣：点击{Text}", "领取");
                    _runtime.Sleep(200);
                    // 点击空白区域继续
                    ra.Click();
                    _runtime.Sleep(250);

                    // 选择角色
                    result = CaptureAndOcr(content);
                    rect = result.FindRectByText(selectCharacterText);
                    if (rect != default)
                    {
                        content.CaptureRectArea.Derive(rect).Click();
                        _runtime.Sleep(400); // 等待动画
                        var success = SelectCharacter(content);
                        if (success)
                        {
                            _expeditionCount++;
                        }
                    }
                }
                else
                {
                    TaskControl.Logger.LogWarning("探索派遣：找不到 {Text} 文字", "领取");
                }
            }
            else
            {
                break;
            }
        }
    }

    private bool SelectCharacter(CaptureContent content)
    {
        var captureRect = _runtime.SystemInfo.CaptureAreaRect;
        var result = CaptureAndOcr(content, new Rect(0, 0, captureRect.Width / 2, captureRect.Height));
        if (result.RegionHasText(GameTextService.Instance.Get(GameTextKeys.Common.CharacterSelection)))
        {
            var cards = GetCharacterCards(result);
            if (cards.Count > 0)
            {
                var card = cards.FirstOrDefault(c =>
                    c.Idle && c.Name != null && ExpeditionCharacterList.Contains(c.Name)) ?? cards.First(c => c.Idle);
                var rect = card.Rects.First();

                using var ra = content.CaptureRectArea.Derive(rect);
                ra.Click();
                TaskControl.Logger.LogInformation("探索派遣：派遣 {Name}", card.Name);
                _runtime.Sleep(500);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 根据文字识别结果 获取所有角色选项
    /// </summary>
    /// <param name="result"></param>
    /// <returns></returns>
    private List<ExpeditionCharacterCard> GetCharacterCards(OcrResult result)
    {
        var captureRect = _runtime.SystemInfo.CaptureAreaRect;
        var assetScale = _runtime.SystemInfo.AssetScale;

        var ocrResultRects = result.Regions
            .Select(x => x.ToOcrResultRect())
            .Where(r => r.Rect.X + r.Rect.Width < captureRect.Width / 2)
            .OrderBy(r => r.Rect.Y)
            .ThenBy(r => r.Rect.X)
            .ToList();

        var timeReducedText = GameTextService.Instance.Get(GameTextKeys.Guild.ExpeditionTimeReduced);
        var rewardIncreasedText = GameTextService.Instance.Get(GameTextKeys.Guild.ExpeditionRewardIncreased);
        var noBonusText = GameTextService.Instance.Get(GameTextKeys.Guild.ExpeditionNoBonus);
        var completedText = GameTextService.Instance.Get(GameTextKeys.Guild.ExpeditionCompleted);
        var inProgressText = GameTextService.Instance.Get(GameTextKeys.Guild.ExpeditionInProgress);

        var cards = new List<ExpeditionCharacterCard>();
        foreach (var ocrResultRect in ocrResultRects)
        {
            if (ocrResultRect.Text.Contains(timeReducedText) || ocrResultRect.Text.Contains(rewardIncreasedText) ||
                ocrResultRect.Text.Contains(noBonusText))
            {
                var card = new ExpeditionCharacterCard();
                card.Rects.Add(ocrResultRect.Rect);
                card.Addition = ocrResultRect.Text;
                foreach (var ocrResultRect2 in ocrResultRects)
                {
                    if (ocrResultRect2.Rect.Y > ocrResultRect.Rect.Y - 50 * assetScale
                        && ocrResultRect2.Rect.Y + ocrResultRect2.Rect.Height <
                        ocrResultRect.Rect.Y + ocrResultRect.Rect.Height)
                    {
                        if (ocrResultRect2.Text.Contains(completedText) || ocrResultRect2.Text.Contains(inProgressText))
                        {
                            card.Idle = false;
                            var name = ocrResultRect2.Text.Replace(completedText, "").Replace(inProgressText, "").Replace("/", "")
                                .Trim();
                            if (!string.IsNullOrEmpty(name))
                            {
                                card.Name = name;
                            }
                        }
                        else if (!ocrResultRect2.Text.Contains(timeReducedText) && !ocrResultRect2.Text.Contains(rewardIncreasedText) &&
                                 !ocrResultRect2.Text.Contains(noBonusText))
                        {
                            card.Name = ocrResultRect2.Text;
                        }

                        card.Rects.Add(ocrResultRect2.Rect);
                    }
                }

                if (!string.IsNullOrEmpty(card.Name))
                {
                    cards.Add(card);
                }
                else
                {
                    TaskControl.Logger.LogWarning("探索派遣：存在未找到角色命的识别内容");
                }
            }
        }

        return cards;
    }

    private readonly Pen _pen = new(Color.Red, 1);

    private OcrResult CaptureAndOcr(CaptureContent content)
    {
        using var ra = _runtime.CaptureToRectArea();
        var result = OcrFactory.Paddle.OcrResult(ra.CacheGreyMat);
        //VisionContext.Instance().DrawContent.PutOrRemoveRectList("OcrResultRects", result.ToRectDrawableList(_pen));
        return result;
    }

    private OcrResult CaptureAndOcr(CaptureContent content, Rect rect)
    {
        using var ra = _runtime.CaptureToRectArea();
        var result = OcrFactory.Paddle.OcrResult(ra.CacheGreyMat);
        //VisionContext.Instance().DrawContent.PutOrRemoveRectList("OcrResultRects", result.ToRectDrawableList(_pen));
        return result;
    }
}