using System.Diagnostics;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

public sealed class I18nServiceTests
{
    private static string ConvertAsTraditional(string input)
    {
        var previous = I18nService.Instance.CurrentLanguage;
        try
        {
            I18nService.Instance.ChangeLanguage("zh-Hant");
            return I18nService.Instance.ConvertDisplayText(input);
        }
        finally
        {
            I18nService.Instance.ChangeLanguage(previous);
        }
    }

    [Fact]
    public void ConvertDisplayText_SimplifiedMode_ReturnsOriginalText()
    {
        var previous = I18nService.Instance.CurrentLanguage;
        try
        {
            I18nService.Instance.ChangeLanguage(I18nService.DefaultLanguage);
            const string input = "读取User/脚本.txt失败";
            Assert.Equal(input, I18nService.Instance.ConvertDisplayText(input));
        }
        finally
        {
            I18nService.Instance.ChangeLanguage(previous);
        }
    }

    [Theory]
    [InlineData("读取User/脚本.txt失败", "讀取User/脚本.txt失敗")]
    [InlineData("发生错误 读取User/脚本.txt失败", "發生錯誤 讀取User/脚本.txt失敗")]
    [InlineData("日志：读取User/脚本.txt失败", "日誌：讀取User/脚本.txt失敗")]
    [InlineData("打开./User/脚本.txt和../config/设置.json完成", "打開./User/脚本.txt和../config/设置.json完成")]
    [InlineData("加载路径追踪文件: 枫丹/风车菊/01.json", "載入路徑追蹤檔案: 枫丹/风车菊/01.json")]
    [InlineData("读取\"配置/脚本.txt\"失败", "讀取\"配置/脚本.txt\"失敗")]
    [InlineData("正在加载C:\\Users\\测试\\脚本.json，请稍候", "正在載入C:\\Users\\测试\\脚本.json，請稍候")]
    [InlineData("加载\\\\server\\share\\测试.log，完成", "載入\\\\server\\share\\测试.log，完成")]
    [InlineData("详情请查看https://example.com/测试/文档?a=1，感谢支持", "詳情請檢視https://example.com/测试/文档?a=1，感謝支援")]
    [InlineData("开始传送：枫丹 / 枫丹动能科学研究院区", "開始傳送：楓丹 / 楓丹動能科學研究院區")]
    public void ConvertDisplayText_TraditionalMode_PreservesPathsAndConvertsProse(string input, string expected)
    {
        var actual = ConvertAsTraditional(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ConvertDisplayText_LongSeparatorFreeInput_CompletesInLinearTime()
    {
        var longText = new string('a', 100_000);
        var sw = Stopwatch.StartNew();
        var actual = ConvertAsTraditional(longText);
        sw.Stop();

        Assert.Equal(longText, actual);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Conversion took {sw.ElapsedMilliseconds}ms, expected linear time.");
    }
}
