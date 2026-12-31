namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 一个步骤预计消耗的树脂。
/// </summary>
/// <param name="CondensedClaims">使用浓缩树脂领取的次数，每次一个。</param>
/// <param name="OriginalClaims">使用原粹树脂领取的次数。</param>
/// <param name="OriginalPoints">消耗的原粹点数。</param>
/// <param name="IsClaimCountApproximate">原粹档位沿用领奖界面当前选项时，次数只是按 40 档估计，消耗点数不受影响。</param>
public sealed record ResinPlanCost(int CondensedClaims, int OriginalClaims, int OriginalPoints, bool IsClaimCountApproximate)
{
    /// <summary>消耗点数合计，浓缩每个计 60 点。</summary>
    public int Points => OriginalPoints + CondensedClaims * ResinPlanBudget.CondensedPoints;

    /// <summary>领取次数合计。</summary>
    public int Claims => CondensedClaims + OriginalClaims;
}
