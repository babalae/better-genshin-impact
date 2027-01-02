using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.UseRedeemCode;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

/// <summary>
/// 兑换码筛选、结果判定、记录以及与邮件结果合并的测试。
/// </summary>
public class RedeemCodeTests
{
    /// <summary>
    /// 只有出现已知提示才给出对应结果，其他文字不能当作成功或失败。
    /// </summary>
    [Theory]
    [InlineData("兑换成功", RedeemCodeStatus.Succeeded)]
    [InlineData("兑换码已被使用", RedeemCodeStatus.Used)]
    [InlineData("兑换码已过期", RedeemCodeStatus.Expired)]
    [InlineData("无效的兑换码", RedeemCodeStatus.Invalid)]
    [InlineData("兑换码尚未开启", RedeemCodeStatus.NotOpen)]
    [InlineData("兑换奖励", RedeemCodeStatus.Unknown)]
    public void ParseStatus_ReturnsStatusOfKnownText(string text, RedeemCodeStatus expected)
    {
        var texts = UseRedemptionCodeTask.GetResultTexts("zh-Hans");
        Assert.Equal(expected, UseRedemptionCodeTask.ParseStatus(["设置", text], texts));
    }

    /// <summary>
    /// 只取本服务器未过期的兑换码：有效期当天仍有效，没有有效期时保留，重复的只取一次。
    /// </summary>
    [Fact]
    public void GetValidCodes_FiltersByServerAndDate()
    {
        FeedItem[] feeds =
        [
            new() { Title = "前瞻", Valid = "2026-12-07", Codes = ["冰之女皇", " AAA "] },
            new() { Title = "旧活动", Valid = "2026-12-06", Codes = ["OLD"] },
            new() { Title = "长期", Codes = ["AAA", "BBB", ""] },
            new() { Title = "[国际服]前瞻", Valid = "2026-12-07", Codes = ["GLOBAL"] }
        ];
        var today = new DateTime(2026, 12, 7, 23, 0, 0);

        Assert.Equal(["冰之女皇", "AAA", "BBB"], RedeemCodeFeedService.GetValidCodes(feeds, RedeemCodeServerType.Cn, today));
        Assert.Equal(["GLOBAL"], RedeemCodeFeedService.GetValidCodes(feeds, RedeemCodeServerType.Global, today));
    }

    /// <summary>
    /// 只保留有效期未过且至少有一个非空兑换码的条目；有效期当天有效，没有写有效期或格式无法识别时视为未过期。
    /// </summary>
    [Fact]
    public void GetValidFeeds_FiltersExpiredAndEmptyFeeds()
    {
        FeedItem[] feeds =
        [
            new() { Title = "前瞻", Valid = "2026-12-07", Codes = ["冰之女皇"] },
            new() { Title = "旧活动", Valid = "2026-12-06", Codes = ["OLD"] },
            new() { Title = "长期", Codes = ["BBB"] },
            new() { Title = "无法识别", Valid = "待定", Codes = ["CCC"] },
            new() { Title = "空兑换码", Valid = "2026-12-07", Codes = [" ", ""] },
            new() { Title = "无兑换码", Valid = "2026-12-07" }
        ];
        var today = new DateTime(2026, 12, 7, 23, 0, 0);

        var validFeeds = RedeemCodeFeedService.GetValidFeeds(feeds, today);

        Assert.Equal(["前瞻", "长期", "无法识别"], validFeeds.Select(feed => feed.Title));
    }

    /// <summary>
    /// 最新动态过期导致有效版本回退时不提醒；出现比已读版本更新的有效动态才提醒。
    /// </summary>
    [Fact]
    public void IsNewerFeedVersion_IgnoresVersionRegressionAfterNewestFeedExpires()
    {
        FeedItem[] feeds =
        [
            new() { Title = "长期", Time = "2026-12-01 12:00", Codes = ["A"] },
            new() { Title = "前瞻", Time = "2026-12-07 19:00", Valid = "2026-12-07", Codes = ["B"] }
        ];
        var expiredDay = new DateTime(2026, 12, 8);
        var lastReadVersion = "2026-12-07 19:00";

        // 最新动态已过期，有效版本回退到更早的长期动态，不应被当成更新
        var validVersion = RedeemCodeFeedService.GetFeedVersion(RedeemCodeFeedService.GetValidFeeds(feeds, expiredDay));
        Assert.Equal("2026-12-01 12:00", validVersion);
        Assert.False(RedeemCodeFeedService.IsNewerFeedVersion(validVersion, lastReadVersion));
        Assert.False(RedeemCodeFeedService.IsNewerFeedVersion(string.Empty, lastReadVersion));

        // 出现更新的有效动态时才提醒
        var newerFeeds = feeds.Append(new FeedItem { Title = "新活动", Time = "2026-12-10 12:00", Valid = "2026-12-12", Codes = ["C"] });
        var newerVersion = RedeemCodeFeedService.GetFeedVersion(RedeemCodeFeedService.GetValidFeeds(newerFeeds, expiredDay));
        Assert.Equal("2026-12-10 12:00", newerVersion);
        Assert.True(RedeemCodeFeedService.IsNewerFeedVersion(newerVersion, lastReadVersion));
    }

    /// <summary>
    /// 按 UID 区服数字判断服务器，10 位 UID 看从右数第 9 位。
    /// </summary>
    [Theory]
    [InlineData(100000001, RedeemCodeServerType.Cn)]
    [InlineData(500000001, RedeemCodeServerType.Cn)]
    [InlineData(600000001, RedeemCodeServerType.Global)]
    [InlineData(900000001, RedeemCodeServerType.Global)]
    [InlineData(1800000001, RedeemCodeServerType.Global)]
    public void GetServerTypeByUid_UsesRegionDigit(int uid, RedeemCodeServerType expected)
        => Assert.Equal(expected, RedeemCodeFeedService.GetServerTypeByUid(uid));

    /// <summary>
    /// 记录按账号区分，重复添加不产生重复项。
    /// </summary>
    [Fact]
    public void RecordStore_KeepsCodesPerUid()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bgi-redeem-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RedeemCodeRecordStore(directory);
            Assert.Empty(store.Load(100000001));
            store.Add(100000001, ["A"]);
            store.Add(100000001, ["A", "B"]);
            Assert.Equal(["A", "B"], new RedeemCodeRecordStore(directory).Load(100000001));
            Assert.Empty(store.Load(100000002));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// 兑换码阶段没有完成时，即使邮件领取成功也返回 Partial，并保留邮件物品数据。
    /// </summary>
    [Theory]
    [InlineData(true, SoloTaskResultKind.Succeeded)]
    [InlineData(false, SoloTaskResultKind.Partial)]
    public void Combine_ReflectsRedeemStage(bool isComplete, SoloTaskResultKind expected)
    {
        var redeem = new ClaimRedeemCodeAndMailTask.RedeemStage([new("A", RedeemCodeStatus.Used)], "兑换码", isComplete);
        var mail = SoloTaskResult.Success(new ClaimMailRewardsData { Claimed = true }, "邮件");

        var result = ClaimRedeemCodeAndMailTask.Combine(redeem, mail);

        Assert.Equal(expected, result.Kind);
        Assert.True(result.Data!.Claimed);
        Assert.Single(result.Data.RedeemCodes);
    }
}
