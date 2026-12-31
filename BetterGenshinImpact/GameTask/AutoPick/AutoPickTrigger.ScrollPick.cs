using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPick;

/// <summary>
/// 自动拾取的滚轮选择部分：当前行不该拾取时，用滚轮选中列表里的白名单物品。
/// 滚动后不直接拾取，而是回到识别当前行的流程，命中白名单才按拾取键。
/// </summary>
public partial class AutoPickTrigger
{
    /// <summary>
    /// 滚轮拾取的进度
    /// </summary>
    private readonly ScrollPickState _scrollPickState = new();

    /// <summary>
    /// 当前是否使用滚轮拾取：用户打开了开关或启用方要求，并且当前是白名单模式
    /// </summary>
    private bool IsScrollPickActive =>
        _config.AutoPickConfig.Mode == AutoPickMode.Whitelist
        && (_config.AutoPickConfig.ScrollPickEnabled || _externalConfig is { ScrollPick: true });

    /// <summary>
    /// 已找到拾取键时的滚轮拾取流程，每帧只做一步
    /// </summary>
    /// <param name="content">截图内容</param>
    /// <param name="pickRect">拾取键的位置</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    /// <param name="now">本帧时间（毫秒）</param>
    private void ScrollPick(CaptureContent content, Rect pickRect, double scale, long now)
    {
        var region = content.CaptureRectArea;

        // 1. 滚动还没完成时先推进滚动
        var step = _scrollPickState.Next(pickRect.Y, now);
        if (step != ScrollPickStep.Recognize)
        {
            SendScroll(step);
            return;
        }

        // 2. 当前行该拾取时直接拾取。固定使用内置的 Paddle，保证当前行和其他行的识别结果一致
        var text = IsExcludeIcon(region, pickRect, scale) ? string.Empty
            : RecognizeRowText(region, pickRect, scale, Pluggable.Get<IPickTextRecognizer>(PaddlePickTextRecognizer.ImplementationId));
        if (text is null)
        {
            return;
        }

        if (TryMatchWhitelist(text, out var fuzzyRule))
        {
            PickWhitelistText(content, text, fuzzyRule);
            _scrollPickState.OnPicked();
            return;
        }

        // 3. 有滚轮图标才说明有多个选项。只有一个选项时滚轮会缩放镜头，不能滚动
        if (!HasScrollIcon(region, scale) || !_scrollPickState.TryBeginScan(pickRect.Y, text, now))
        {
            return;
        }

        // 4. 选中最近的可拾取行，本帧先滚动一格
        if (FindNearestPickableRow(region, pickRect, scale, OcrFactory.Paddle, out var targetText) is not { } target)
        {
            return;
        }

        _logger.LogInformation("滚轮选择：{Text}，向{Direction} {Count} 格", targetText,
            target.Offset > 0 ? "下" : "上", Math.Abs(target.Offset));
        _scrollPickState.Start(target, scale, now);
        SendScroll(_scrollPickState.Next(pickRect.Y, now));
    }

    /// <summary>
    /// 识别当前行以外的各行，返回最近的可拾取行
    /// </summary>
    /// <param name="region">截图区域</param>
    /// <param name="pickRect">拾取键的位置</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    /// <param name="ocrService">文字识别服务</param>
    /// <param name="targetText">可拾取行的文字，没有时为空</param>
    /// <returns>没有可拾取的行时返回 null</returns>
    internal PickListRow? FindNearestPickableRow(ImageRegion region, Rect pickRect, double scale, IOcrService ocrService, out string targetText)
    {
        targetText = string.Empty;
        var rows = new List<PickListRow>();
        var textMats = new List<Mat>();
        try
        {
            // 1. 按固定行距截取各行文字，没有文字的行跳过
            foreach (var row in PickListLayout.GetOtherRows(pickRect, scale))
            {
                var textRect = GetTextRect(row.PickRect, scale);
                if (!IsInside(region, textRect))
                {
                    continue;
                }

                using var rowMat = new Mat(region.SrcMat, textRect);
                if (PaddlePickTextRecognizer.CropText(rowMat) is { } textMat)
                {
                    rows.Add(row);
                    textMats.Add(textMat);
                }
            }

            if (rows.Count == 0)
            {
                return null;
            }

            // 2. 各行已按由近到远排列，取第一个可拾取的。图标只在文字命中后检查，减少找图次数
            var results = ocrService.OcrResultLinesWithoutDetector([.. textMats]);
            for (var i = 0; i < rows.Count; i++)
            {
                var text = ProcessOcrText(results[i].Text);
                if (TryMatchWhitelist(text, out var fuzzyRule) && !IsExcludeIcon(region, rows[i].PickRect, scale))
                {
                    targetText = fuzzyRule?.Text ?? text;
                    return rows[i];
                }
            }

            return null;
        }
        finally
        {
            textMats.ForEach(mat => mat.Dispose());
        }
    }

    /// <summary>
    /// 发送一格滚轮，等待时不发送
    /// </summary>
    private static void SendScroll(ScrollPickStep step)
    {
        if (step == ScrollPickStep.ScrollUp)
        {
            InputHub.Foreground.Mouse.VerticalScroll(1);
        }
        else if (step == ScrollPickStep.ScrollDown)
        {
            InputHub.Foreground.Mouse.VerticalScroll(-1);
        }
    }
}
