using BetterGenshinImpact.GameTask.AutoFight.Config;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoFight.Script;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

public class ESkillCdTrackerTests : IDisposable
{
    private readonly string _name = Guid.NewGuid().ToString();
    public void Dispose() => ESkillCdTracker.Reset(_name);

    [Theory]
    [InlineData("6", 6d, 6d)]
    [InlineData("8", null, 8d)]
    [InlineData("9", null, 9d)]
    [InlineData("10", null, null)]
    [InlineData("", null, null)]
    public void ParseSkillCd_OnlyBackgroundCheckAcceptsKazuhaHoldCooldown(string text, double? normal, double? background)
    {
        var kazuha = DefaultAutoFightConfig.CombatAvatarMap["枫原万叶"];
        Assert.Equal(normal, Avatar.ParseSkillCd(text, kazuha));
        Assert.Equal(background, Avatar.ParseSkillCd(text, kazuha, includeHold: true));
    }

    [Fact]
    public void ObserveSeconds_RetriesMissAndReusesSuccessfulReadForSamePress()
    {
        var attempt = ESkillCdTracker.BeginAttempt(_name);
        var frame = attempt.StartedAt;
        Assert.Null(ESkillCdTracker.ObserveSeconds(attempt, frame, () => null));
        Assert.False(attempt.ConfirmedCooldown);

        frame = DateTime.UtcNow;
        Assert.True(ESkillCdTracker.ObserveSeconds(attempt, frame, () => 60) > 0);
        var fromHud = ESkillCdTracker.BeginHudAttempt(_name, attempt.StartedAt.AddTicks(-1), frame);
        Assert.Same(attempt, fromHud);
        Assert.True(ESkillCdTracker.ObserveSeconds(fromHud, DateTime.UtcNow,
            () => throw new InvalidOperationException("同一次施放重复执行了 OCR")) > 0);
        Assert.Equal(frame.AddSeconds(60), attempt.MeasuredUntil);
        Assert.True(attempt.ConfirmedCooldown);
    }

    [Fact]
    public void BeginAttemptAndReset_RejectOldObservations()
    {
        var first = ESkillCdTracker.BeginAttempt(_name, DateTime.UtcNow.AddSeconds(-1));
        ESkillCdTracker.ObserveSeconds(first, first.StartedAt, () => 60);
        var second = ESkillCdTracker.BeginAttempt(_name);
        Assert.False(second.ConfirmedCooldown);
        Assert.Equal(default(DateTime), second.MeasuredUntil);

        // 延迟到达的旧按键也不能替换刚登记的新施放。
        var stalePress = ESkillCdTracker.BeginHudAttempt(_name, first.StartedAt.AddTicks(-1), first.StartedAt);
        Assert.False(ESkillCdTracker.IsCurrent(stalePress));
        Assert.Same(second, ESkillCdTracker.Current(_name));
        Assert.Null(ESkillCdTracker.ObserveSeconds(first, DateTime.UtcNow,
            () => throw new InvalidOperationException("旧施放启动了识别")));

        ESkillCdTracker.Reset(_name);
        Assert.False(ESkillCdTracker.IsCurrent(second));
        ESkillCdTracker.RecordReady(second, DateTime.UtcNow);
        ESkillCdTracker.RecordEstimate(second, 80);
        Assert.Equal(0d, ESkillCdTracker.GetRemainingCd(_name));
        Assert.Equal(default(DateTime), ESkillCdTracker.Current(_name).MeasuredUntil);
    }

    [Fact]
    public void RecordEstimate_SeparatesScriptAndHudUntilSharedMeasurement()
    {
        var attempt = ESkillCdTracker.BeginAttempt(_name);
        ESkillCdTracker.RecordHudEstimate(attempt, 90);
        Assert.Equal(0d, ESkillCdTracker.GetRemainingCd(_name));
        ESkillCdTracker.RecordEstimate(attempt, 40);
        Assert.InRange(ESkillCdTracker.GetRemainingCd(_name), 1d, 40d);
        Assert.InRange(ESkillCdTracker.GetHudRemainingCd(_name), 60d, 90d);
        Assert.Equal(default(DateTime), attempt.MeasuredUntil);
        Assert.False(attempt.ConfirmedCooldown);

        var frame = DateTime.UtcNow;
        ESkillCdTracker.ObserveSeconds(attempt, frame, () => 30);
        ESkillCdTracker.RecordEstimate(attempt, 80);
        ESkillCdTracker.RecordHudEstimate(attempt, 70);
        Assert.Equal(frame.AddSeconds(30), attempt.MeasuredUntil);
        Assert.InRange(ESkillCdTracker.GetRemainingCd(_name), 1d, 30d);
        Assert.InRange(ESkillCdTracker.GetHudRemainingCd(_name), 1d, 30d);
    }

    [Theory]
    [InlineData("莉奈娅", true)]
    [InlineData("玛薇卡", false)]
    [InlineData("法尔伽", false)]
    public void ApplyFallback_AfterReadyRetainsCharacterPolicyOnlyForScript(string name, bool setFull)
    {
        ESkillCdTracker.Reset(name);
        try
        {
            var attempt = ESkillCdTracker.BeginAttempt(name);
            var frame = attempt.StartedAt;
            ESkillCdTracker.RecordReady(attempt, frame);
            double full = DefaultAutoFightConfig.CombatAvatarMap[name].SkillCd;
            ESkillCdTracker.RecordEstimate(attempt, full / 2);
            var estimated = ESkillCdTracker.ApplyFallback(attempt, log: false);
            if (setFull) Assert.Equal(full, estimated);
            else Assert.InRange(estimated, double.Epsilon, full / 2);
            Assert.True(ESkillCdTracker.GetRemainingCd(name) > 0);
            Assert.Equal(0d, ESkillCdTracker.GetHudRemainingCd(name));
            Assert.Equal(frame, attempt.MeasuredUntil);

            frame = DateTime.UtcNow;
            ESkillCdTracker.ObserveSeconds(attempt, frame, () => 60);
            Assert.Equal(frame.AddSeconds(60), attempt.MeasuredUntil);
            Assert.InRange(ESkillCdTracker.GetRemainingCd(name), 30d, 60d);
            Assert.InRange(ESkillCdTracker.GetHudRemainingCd(name), 30d, 60d);
        }
        finally
        {
            ESkillCdTracker.Reset(name);
        }
    }

    [Fact]
    public void BackgroundRead_RetainsMissingStateOnOldFrameOrMissEvenForFallbackCharacter()
    {
        const string name = "莉奈娅";
        ESkillCdTracker.Reset(name);
        try
        {
            var attempt = ESkillCdTracker.BeginAttempt(name);
            ESkillCdTracker.TryObserveInBackground(attempt, attempt.StartedAt.AddTicks(-1),
                () => throw new InvalidOperationException("不应读取施放前的截图"), default);
            ESkillCdTracker.TryObserveInBackground(attempt, DateTime.UtcNow, () => null, default);
            Assert.Equal(0d, ESkillCdTracker.GetRemainingCd(name));
            Assert.True(ESkillCdTracker.NeedsMeasurement(attempt, DateTime.UtcNow));
            Assert.False(attempt.ConfirmedCooldown);

            var frame = DateTime.UtcNow;
            ESkillCdTracker.TryObserveInBackground(attempt, frame, () => 60, default);
            Assert.Equal(frame.AddSeconds(60), attempt.MeasuredUntil);
            Assert.False(ESkillCdTracker.NeedsMeasurement(attempt, DateTime.UtcNow));
            ESkillCdTracker.TryObserveInBackground(attempt, DateTime.UtcNow,
                () => throw new InvalidOperationException("已有实测仍启动了后台识别"), default);
        }
        finally
        {
            ESkillCdTracker.Reset(name);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BackgroundRead_DiscardsResultWhenCanceledOrSupersededDuringOcr(bool cancel)
    {
        using var source = new CancellationTokenSource();
        var first = ESkillCdTracker.BeginAttempt(_name);
        ESkillCdTracker.TryObserveInBackground(first, DateTime.UtcNow, () =>
        {
            if (cancel) source.Cancel();
            else ESkillCdTracker.BeginAttempt(_name);
            return 60;
        }, source.Token);
        Assert.Equal(default(DateTime), first.MeasuredUntil);
        Assert.Equal(default(DateTime), ESkillCdTracker.Current(_name).MeasuredUntil);
        Assert.True(ESkillCdTracker.IsReady(_name));
    }

    [Fact]
    public async Task ConcurrentReads_SkipBackgroundWorkAndShareOneForegroundResult()
    {
        var attempt = ESkillCdTracker.BeginAttempt(_name);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var read = Task.Run(() => ESkillCdTracker.ObserveSeconds(attempt, DateTime.UtcNow, () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("后台补测阻塞了前台识别");
            return 60;
        }));
        Task<double?> second;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            ESkillCdTracker.TryObserveInBackground(attempt, DateTime.UtcNow,
                () => throw new InvalidOperationException("前台识别中又执行了后台 OCR"), default);
            second = Task.Run(() => ESkillCdTracker.ObserveSeconds(attempt, DateTime.UtcNow,
                () => throw new InvalidOperationException("并发的前台判断重复执行了 OCR")));
        }
        finally
        {
            release.Set();
        }
        Assert.True(await read > 0);
        Assert.True(await second > 0);
    }
}
