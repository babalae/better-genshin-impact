using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.ResinPlan;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ResinPlanTests;

/// <summary>
/// 体力计划的排程（执行与预览共用）与预览推算：步骤顺序、跳过原因、预留原粹，以及给定体力后各步骤的消耗。
/// </summary>
public sealed class ResinPlanPreviewTests
{
    /// <summary>默认选择：跟随培养计划、幽境危战与地脉花开启，首领关闭。</summary>
    private static readonly ResinPlanOptions Default = new() { BossName = "无相之雷", LeyLineCountry = "蒙德", LeyLineType = "启示之花" };

    /// <summary>没有任何活动。</summary>
    private static readonly ResinPlanEventReport NoEvent = new() { Recognized = true, StygianBurst = StygianBurstState.Ended };

    /// <summary>紊乱爆发期。</summary>
    private static readonly ResinPlanEventReport Burst = new() { Recognized = true, StygianBurst = StygianBurstState.Active };

    /// <summary>测试用的秘境类型，不读取 tp.json。</summary>
    private static string? DomainType(string name) => name switch
    {
        "圣遗物秘境" => "BlessDomain", "天赋秘境" => "MasteryDomain", "武器秘境" => "ForgeryDomain", _ => null
    };

    /// <summary>移涌活动。</summary>
    /// <param name="kind">活动。</param>
    /// <param name="remaining">今日剩余双倍次数。</param>
    private static ResinPlanEventReport Overflow(ResinPlanOverflowEvent kind, int? remaining = 3) => new()
    {
        Recognized = true, StygianBurst = StygianBurstState.Ended,
        Overflows = { new ResinPlanOverflowStatus { Event = kind, RemainingClaims = remaining, DailyClaims = 3 } }
    };

    /// <summary>推算一次运行。</summary>
    private static ResinPlanPreview Preview(ResinPlanOptions options, ResinPlanEventReport? events, int original, int condensed)
        => ResinPlanPreview.Create(options, events, new ResinPlanStock(original, 200, condensed), DomainType);

    /// <summary>阶段与结果，便于整体比较。</summary>
    private static (ResinPlanStage, ResinPlanPreviewState)[] States(ResinPlanPreview preview)
        => preview.Steps.Select(step => (step.Item.Stage, step.State)).ToArray();

    /// <summary>平时：养成优先用完全部体力，危战因不在爆发期跳过，地脉花只作备用，备选秘境轮不到。</summary>
    [Fact]
    public void Default_TrainingFirstThenStandby()
    {
        var preview = Preview(Default with { FallbackDomain = "圣遗物秘境" }, NoEvent, 160, 2);
        Assert.Equal(
        [
            (ResinPlanStage.TrainingDomain, ResinPlanPreviewState.Run), (ResinPlanStage.Stygian, ResinPlanPreviewState.Skip),
            (ResinPlanStage.LeyLine, ResinPlanPreviewState.Standby), (ResinPlanStage.FallbackDomain, ResinPlanPreviewState.Skip)
        ], States(preview));
        Assert.Equal(AutoStygianOnslaughtTask.EventEndedReason, preview.Steps[1].Item.SkipCode);
        Assert.Equal(new ResinPlanCost(2, 4, 160, true), preview.Steps[0].Cost);
        Assert.Equal(preview.Steps[0].Cost, preview.Steps[2].Cost);
        Assert.Equal((280, 0, 0), (preview.SpentPoints, preview.Left.Original, preview.Left.KnownCondensed));
    }

    /// <summary>没有设置备选秘境时，只有体力还有剩余才提示保留；关闭秘境后不出现备选秘境。</summary>
    [Fact]
    public void Fallback_MentionedOnlyWhenResinLeft()
    {
        Assert.DoesNotContain(Preview(Default, NoEvent, 160, 0).Steps, step => step.Item.Stage == ResinPlanStage.FallbackDomain);
        var kept = Preview(Default with { LeyLineEnabled = false }, NoEvent, 160, 0).Steps[^1];
        Assert.Equal((ResinPlanStage.FallbackDomain, ResinPlanReasons.NoFallbackDomain), (kept.Item.Stage, kept.Item.SkipCode));
        Assert.DoesNotContain(ResinPlanSchedule.Build(Default with { DomainEnabled = false, FallbackDomain = "圣遗物秘境" }, NoEvent, DomainType),
            item => item.Stage == ResinPlanStage.FallbackDomain);
    }

    /// <summary>指定秘境用完剩余体力，后面的地脉花不再有体力，也没有备选秘境；没有选择秘境时说明原因，体力交给地脉花。</summary>
    [Fact]
    public void ManualDomain_UsesAllResin()
    {
        var preview = Preview(Default with { DomainName = "圣遗物秘境", DomainSunday = "2" }, NoEvent, 170, 1);
        Assert.Equal(
        [
            (ResinPlanStage.TrainingDomain, ResinPlanPreviewState.Run), (ResinPlanStage.Stygian, ResinPlanPreviewState.Skip),
            (ResinPlanStage.LeyLine, ResinPlanPreviewState.Skip)
        ], States(preview));
        var domain = preview.Steps[0];
        Assert.Equal(("圣遗物秘境", "2", "指定秘境"), (domain.Item.DomainName, domain.Item.DomainSunday, domain.Item.Name));
        Assert.Equal((1, 160), (domain.Cost!.CondensedClaims, domain.Cost.OriginalPoints));
        Assert.Equal((220, 10), (preview.SpentPoints, preview.Left.Original));

        preview = Preview(Default with { DomainName = "" }, NoEvent, 100, 0);
        Assert.Equal(ResinPlanReasons.DomainNotSelected, preview.Steps[0].Item.SkipCode);
        Assert.Equal((ResinPlanStage.LeyLine, ResinPlanPreviewState.Run), States(preview)[^1]);
    }

    /// <summary>首领按次数只用原粹，剩余交给秘境；刷至耗尽时用完全部整 40 点。</summary>
    [Theory]
    [InlineData(1, 1, 40)]
    [InlineData(9, 4, 160)]
    [InlineData(null, 4, 160)]
    public void Boss_UsesOriginalOnly(int? limit, int claims, int points)
    {
        var preview = Preview(Default with { BossEnabled = true, BossRunLimit = limit }, NoEvent, 170, 2);
        var boss = preview.Steps[0];
        Assert.Equal((ResinPlanStage.Boss, new ResinPlanCost(0, claims, points, false)), (boss.Item.Stage, boss.Cost));
        Assert.Equal(2, preview.Steps[1].Cost!.CondensedClaims);
    }

    /// <summary>没有选择首领时写明原因，不为它预留原粹，体力照常交给后面的步骤。</summary>
    [Fact]
    public void Boss_WithoutNameIsSkipped()
    {
        var preview = Preview(Default with { CraftFirst = true, BossEnabled = true, BossName = "", BossRunLimit = null }, NoEvent, 180, 0);
        Assert.Equal((0, 3), (preview.Steps[0].Item.OriginalReserve, preview.Steps[0].CraftedCount));
        Assert.Equal((ResinPlanPreviewState.Skip, ResinPlanReasons.BossNotSelected), (preview.Steps[1].State, preview.Steps[1].Item.SkipCode));
        Assert.Equal(3, preview.Steps[2].Cost!.CondensedClaims);
    }

    /// <summary>限定用量：浓缩先占用预算，总消耗不超过上限，后面的步骤写明达到上限。</summary>
    [Fact]
    public void Limit_CapsTotal()
    {
        var preview = Preview(Default with { MaxResin = 100, DomainName = "圣遗物秘境" }, NoEvent, 200, 1);
        Assert.Equal(new ResinPlanCost(1, 2, 40, false), preview.Steps[0].Cost);
        Assert.Equal((100, 160, 0), (preview.SpentPoints, preview.Left.Original, preview.Left.KnownCondensed));
        Assert.Equal(ResinPlanReasons.BudgetReachedMessage, preview.Steps[^1].Message);
    }

    /// <summary>合成为首领留出原粹：180 原粹、首领 1 次时合成 2 个，首领仍能执行。</summary>
    [Fact]
    public void Craft_ReservesOriginalForBoss()
    {
        var preview = Preview(Default with { CraftFirst = true, BossEnabled = true }, NoEvent, 180, 0);
        Assert.Equal((ResinPlanStage.Craft, 40, 2), (preview.Steps[0].Item.Stage, preview.Steps[0].Item.OriginalReserve, preview.Steps[0].CraftedCount));
        Assert.Equal(40, preview.Steps[1].Cost!.OriginalPoints);
        Assert.Equal(new ResinPlanCost(2, 1, 20, true), preview.Steps[2].Cost);
        Assert.Equal((180, 0, 0), (preview.SpentPoints, preview.Left.Original, preview.Left.KnownCondensed));
    }

    /// <summary>移涌活动：先按所选档位领完双倍，再执行后面的任务；合成时为双倍预留原粹。</summary>
    [Theory]
    [InlineData(false, 2, 80)]
    [InlineData(true, 3, 60)]
    public void Overflow_ClaimsDoublesFirst(bool strict, int claims, int points)
    {
        var preview = Preview(Default with { EventStrictResin = strict, CraftFirst = true }, Overflow(ResinPlanOverflowEvent.LeyLineOverflow), 200, 0);
        Assert.Equal([ResinPlanStage.Craft, ResinPlanStage.Event, ResinPlanStage.TrainingDomain, ResinPlanStage.Stygian, ResinPlanStage.LeyLine],
            preview.Steps.Select(step => step.Item.Stage));
        Assert.Equal(points, preview.Steps[0].Item.OriginalReserve);
        Assert.Equal((claims, points), (preview.Steps[1].Cost!.OriginalClaims, preview.Steps[1].Cost!.OriginalPoints));
    }

    /// <summary>移涌秘境：单独指定优先；其次用类型合适的指定秘境；都没有时跟随培养计划。指定了不适用的秘境时跳过。</summary>
    [Theory]
    [InlineData(ResinPlanOverflowEvent.MaterialOverflow, AutoDomainTask.TrainingGuideOption, "", "", null)]
    [InlineData(ResinPlanOverflowEvent.MaterialOverflow, "天赋秘境", "", "天赋秘境", null)]
    [InlineData(ResinPlanOverflowEvent.MaterialOverflow, "天赋秘境", "武器秘境", "武器秘境", null)]
    [InlineData(ResinPlanOverflowEvent.MaterialOverflow, "圣遗物秘境", "", "", null)]
    [InlineData(ResinPlanOverflowEvent.BlessingOverflow, "圣遗物秘境", "", "圣遗物秘境", null)]
    [InlineData(ResinPlanOverflowEvent.BlessingOverflow, "天赋秘境", "", "", null)]
    [InlineData(ResinPlanOverflowEvent.BlessingOverflow, "圣遗物秘境", "天赋秘境", "天赋秘境", ResinPlanReasons.EventDomainMissing)]
    public void Overflow_ChoosesDomain(ResinPlanOverflowEvent kind, string domain, string overflowDomain, string expected, string? skipCode)
    {
        var options = Default with
        {
            DomainName = domain, MaterialOverflowDomain = overflowDomain, BlessingOverflowDomain = overflowDomain
        };
        var item = ResinPlanSchedule.Build(options, Overflow(kind), DomainType)[0];
        Assert.Equal((ResinPlanStage.Event, expected, skipCode), (item.Stage, item.DomainName, item.SkipCode));
    }

    /// <summary>移涌领取的前提不满足时写明原因；关闭优先满足活动后不再列出。</summary>
    [Fact]
    public void Overflow_SkipsWithReason()
    {
        var leyLine = Overflow(ResinPlanOverflowEvent.LeyLineOverflow);
        Assert.Equal(ResinPlanReasons.EventTaskDisabled, Build(Default with { LeyLineEnabled = false }, leyLine)[0].SkipCode);
        Assert.Equal(ResinPlanReasons.EventTaskDisabled,
            Build(Default with { DomainEnabled = false }, Overflow(ResinPlanOverflowEvent.MaterialOverflow))[0].SkipCode);
        Assert.Equal(ResinPlanReasons.EventClaimsUsedUp, Build(Default, Overflow(ResinPlanOverflowEvent.LeyLineOverflow, 0))[0].SkipCode);
        Assert.DoesNotContain(Build(Default with { EventPriority = false }, leyLine), item => item.Stage == ResinPlanStage.Event);

        // 领不到双倍时不为它预留原粹
        Assert.Equal(0, Build(Default with { CraftFirst = true, LeyLineEnabled = false }, leyLine)[0].OriginalReserve);

        static IReadOnlyList<ResinPlanItem> Build(ResinPlanOptions options, ResinPlanEventReport events)
            => ResinPlanSchedule.Build(options, events, DomainType);
    }

    /// <summary>紊乱爆发期：危战优先用完体力，首领与秘境暂停且合成不为首领预留；关闭优先满足活动后危战排在秘境之后。</summary>
    [Fact]
    public void Burst_PausesBossAndDomain()
    {
        var options = Default with { BossEnabled = true, CraftFirst = true };
        var preview = Preview(options, Burst, 180, 0);
        Assert.Equal(
        [
            (ResinPlanStage.Craft, ResinPlanPreviewState.Run), (ResinPlanStage.Event, ResinPlanPreviewState.Run),
            (ResinPlanStage.Boss, ResinPlanPreviewState.Skip), (ResinPlanStage.TrainingDomain, ResinPlanPreviewState.Skip),
            (ResinPlanStage.LeyLine, ResinPlanPreviewState.Skip)
        ], States(preview));
        Assert.Equal((0, 3), (preview.Steps[0].Item.OriginalReserve, preview.Steps[0].CraftedCount));
        Assert.Equal(ResinPlanReasons.BurstMessage("首领讨伐"), preview.Steps[2].Message);
        Assert.Equal(180, preview.SpentPoints);

        Assert.Equal([ResinPlanStage.TrainingDomain, ResinPlanStage.Stygian, ResinPlanStage.LeyLine],
            Preview(Default with { EventPriority = false }, Burst, 180, 0).Steps.Select(step => step.Item.Stage));
        // 危战关闭时说明原因，不影响首领与秘境
        Assert.Equal([ResinPlanPreviewState.Skip, ResinPlanPreviewState.Run, ResinPlanPreviewState.Run, ResinPlanPreviewState.Standby],
            Preview(Default with { StygianEnabled = false, BossEnabled = true }, Burst, 180, 0).Steps.Select(step => step.State));
    }

    /// <summary>没有识别到活动时不安排活动阶段，危战仍保留由任务自行判断。</summary>
    [Fact]
    public void UnknownEvents_KeepStygian()
        => Assert.Equal([(ResinPlanStage.TrainingDomain, null), (ResinPlanStage.Stygian, null), (ResinPlanStage.LeyLine, null),
                (ResinPlanStage.FallbackDomain, (string?)ResinPlanReasons.NoFallbackDomain)],
            ResinPlanSchedule.Build(Default, null, DomainType).Select(item => (item.Stage, item.SkipCode)));
}
