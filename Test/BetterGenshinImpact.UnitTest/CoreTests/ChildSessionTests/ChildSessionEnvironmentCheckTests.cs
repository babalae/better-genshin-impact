using System;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Service.ChildSession;

namespace BetterGenshinImpact.UnitTest.CoreTests.ChildSessionTests;

/// <summary>
/// 桌面分身环境预检中 TermService 的 ServiceDll 劫持判定规则。
///
/// 预检结论依机器而异，所以这里只断言判定规则，不断言某台机器一定会检出什么。
/// </summary>
public class ChildSessionEnvironmentCheckTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void IsServiceDllHijacked_ShouldIgnoreEmptyValues(string? serviceDll, bool expected)
    {
        // 空值交给「ServiceDll 缺失」那条结论，这里不算劫持。
        Assert.Equal(expected, ChildSessionEnvironmentCheck.IsServiceDllHijacked(serviceDll));
    }

    [Fact]
    public void IsServiceDllHijacked_ShouldAcceptNativePath()
    {
        Assert.False(ChildSessionEnvironmentCheck.IsServiceDllHijacked(
            ChildSessionEnvironmentCheck.GetNativeServiceDllPath()));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\superrdp.dll")]
    [InlineData(@"C:\Windows\System32\rdpwrap.dll")]
    [InlineData(@"%SystemRoot%\System32\RDPWrappers.dll")]
    public void IsServiceDllHijacked_ShouldReportForeignDllByName(string serviceDll)
    {
        // 判定按「是否等于原生路径」，所以改名版本（superrdp 等）同样能被抓到。
        Assert.True(ChildSessionEnvironmentCheck.IsServiceDllHijacked(serviceDll));
    }

    [Fact]
    public void IsServiceDllHijacked_ShouldTreatMalformedPathAsSuspicious()
    {
        // 路径畸形时不能静默放行。
        Assert.True(ChildSessionEnvironmentCheck.IsServiceDllHijacked("::not-a-path::"));
    }
}
