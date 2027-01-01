using BetterGenshinImpact.GameTask.Common.Reward;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.RewardTests;

/// <summary>
/// 奖励卡片定位测试。
/// </summary>
public class RewardResultRecognizerTests
{
    /// <summary>
    /// 邮件“获得”弹窗的卡片比秘境结算页高，使用邮件条带应定位到完整卡片，默认条带则会丢弃它。
    /// </summary>
    [Fact]
    public void DetectCardRects_MailPopup_RequiresMailBand()
    {
        // 按实际弹窗的位置画出卡片底部的浅色数量条
        using var screen = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(60, 50, 50));
        Cv2.Rectangle(screen, new Rect(897, 559, 126, 28), new Scalar(220, 229, 233), -1);

        using var mailBand = new Mat(screen, RewardResultRecognizer.MailCardBand);
        using var defaultBand = new Mat(screen, RewardResultRecognizer.DefaultCardBand);

        var card = Assert.Single(RewardResultRecognizer.DetectCardRects(mailBand));
        Assert.InRange(card.X + RewardResultRecognizer.MailCardBand.X, 896, 899);
        Assert.InRange(card.Y + RewardResultRecognizer.MailCardBand.Y, 432, 436);
        Assert.Empty(RewardResultRecognizer.DetectCardRects(defaultBand));
    }
}
