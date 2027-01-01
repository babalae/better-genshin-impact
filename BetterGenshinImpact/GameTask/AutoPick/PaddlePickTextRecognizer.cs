using System.Diagnostics;
using BetterGenshinImpact.Core.Recognition.OCR;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPick;

/// <summary>
/// 内置的拾取文字识别，是拾取文字识别可插拔能力的默认实现：截出文字部分后交给全局 OCR。
/// </summary>
/// <param name="ocr">全局 OCR 的代理，使用的模型由设置页“OCR 配置”决定。</param>
[PluggableImpl("paddle", "Paddle", IsDefault = true, Description = "使用“OCR 配置”中选择的模型，可识别所有文字。")]
public sealed class PaddlePickTextRecognizer(IOcrService ocr) : IPickTextRecognizer
{
    /// <summary>
    /// 完整的实现标识，用于固定使用本实现的场景。
    /// </summary>
    public const string ImplementationId = "builtin.paddle";

    /// <inheritdoc />
    public string Recognize(Mat textMat)
    {
        // 截取只包含文字的区域
        using var textOnlyMat = CropText(textMat);
        if (textOnlyMat is not null)
        {
            return ocr.OcrWithoutDetector(textOnlyMat);

            // if (RuntimeHelper.IsDebug)
            // {
            //     // 如果不等于正确文字，则保存图片
            //     if (text != "烹饪")
            //     {
            //         var path = Global.Absolute("log/pick");
            //         Directory.CreateDirectory(path);
            //         var str = $"{DateTime.Now:yyyyMMddHHmmssfff}";
            //         // textMat.SaveImage(Path.Combine(path, $"pick_ocr_ori_{str}.png"));
            //         // 画上 boundingRect
            //         Cv2.Rectangle(textMat, boundingRect, new Scalar(0, 0, 255), 1);
            //         textMat.SaveImage(Path.Combine(path, $"pick_ocr_rect_{str}.png"));
            //         bin.SaveImage(Path.Combine(path, $"bin_{str}.png"));
            //     }
            // }
        }

        Debug.WriteLine("-- 无法识别到有效文字区域，尝试直接OCR DET");
        return ocr.Ocr(textMat);
    }

    /// <summary>
    /// 截取只包含文字的区域，由调用方释放
    /// </summary>
    /// <param name="textMat">一行选项的文字区域</param>
    /// <returns>没有找到有效文字时返回 null</returns>
    internal static Mat? CropText(Mat textMat)
    {
        var boundingRect = TextRectExtractor.GetTextBoundingRect(textMat);
        // var boundingRect = new Rect(); // 不使用自己写的文字区域提取
        // 如果找到有效区域
        if (boundingRect.X < 20 && boundingRect.Width > 5 && boundingRect.Height > 5)
        {
            return new Mat(textMat, new Rect(0, 0,
                boundingRect.Right + 5 < textMat.Width ? boundingRect.Right + 5 : textMat.Width, textMat.Height));
        }

        return null;
    }
}
