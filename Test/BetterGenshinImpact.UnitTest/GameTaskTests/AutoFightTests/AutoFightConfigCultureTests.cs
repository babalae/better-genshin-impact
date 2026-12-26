using System.Globalization;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Model;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

/// <summary>
/// 自动战斗配置中的浮点数字段必须按固定小数点解析，不受系统区域设置影响。
/// </summary>
public class AutoFightConfigCultureTests
{
    /// <summary>
    /// 小数点为 ',' 的区域也应将配置中的 "0.4" 解析为 400 毫秒，而不是当作千分位读成 4 秒。
    /// </summary>
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void FinishDetectConfig_BeforeDetectDelay_UsesInvariantDecimalPoint(string cultureName)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var finishDetectConfig = new AutoFightParam.FightFinishDetectConfig
            {
                BeforeDetectDelay = "0.4"
            };

            var config = new AutoFightTask.TaskFightFinishDetectConfig(finishDetectConfig);

            Assert.Equal(400, config.DetectDelayTime);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// 角色手动 CD 的手写配置固定使用 '.' 作为小数点，不应随系统区域设置改变。
    /// </summary>
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void ParseActionSchedulerByCd_UsesInvariantDecimalPoint(string cultureName)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);

            Assert.Equal(0.4, Avatar.ParseActionSchedulerByCd("芙宁娜", "芙宁娜,0.4;钟离,12"));
            Assert.Equal(12, Avatar.ParseActionSchedulerByCd("钟离", "芙宁娜,0.4;钟离,12"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
