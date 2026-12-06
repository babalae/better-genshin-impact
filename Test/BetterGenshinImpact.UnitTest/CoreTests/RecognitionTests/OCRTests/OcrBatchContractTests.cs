using BetterGenshinImpact.Core.Recognition.OCR.Paddle;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests.OCRTests;

/// <summary>模型准入按张量契约判断，避免给固定 batch 或其他布局误启用多行提交。</summary>
public class OcrBatchContractTests
{
    /// <summary>不同模型高度与字典大小均可使用相同的动态 batch 契约。</summary>
    [Theory]
    [InlineData(32, 97)] [InlineData(48, 6625)] [InlineData(48, 18710)]
    public void AcceptsCompatibleDynamicModels(int height, int labels)
        => Assert.True(OrtOcrInferenceSession.HasBatchContract(typeof(float), [-1, 3, height, -1],
            typeof(float), [-1, -1, labels], height));

    /// <summary>拒绝固定 batch、NHWC、通道或高度不符、固定宽度及非 CTC 输出。</summary>
    [Theory]
    [InlineData(new[] { 1, 3, 48, -1 }, new[] { -1, -1, 97 })]
    [InlineData(new[] { 8, 3, 48, -1 }, new[] { -1, -1, 97 })]
    [InlineData(new[] { -1, 48, -1, 3 }, new[] { -1, -1, 97 })]
    [InlineData(new[] { -1, 1, 48, -1 }, new[] { -1, -1, 97 })]
    [InlineData(new[] { -1, 3, 32, -1 }, new[] { -1, -1, 97 })]
    [InlineData(new[] { -1, 3, 48, 320 }, new[] { -1, -1, 97 })]
    [InlineData(new[] { -1, 3, 48, -1 }, new[] { 1, -1, 97 })]
    [InlineData(new[] { -1, 3, 48, -1 }, new[] { -1, 97 })]
    [InlineData(new[] { -1, 3, 48, -1 }, new[] { -1, -1, 1 })]
    public void RejectsIncompatibleShapes(int[] input, int[] output)
        => Assert.False(OrtOcrInferenceSession.HasBatchContract(typeof(float), input, typeof(float), output, 48));

    /// <summary>当前预处理和解码使用 float32，不自动接管其他元素类型。</summary>
    [Fact]
    public void RejectsOtherElementTypes()
    {
        Assert.False(OrtOcrInferenceSession.HasBatchContract(typeof(Half), [-1, 3, 48, -1], typeof(float), [-1, -1, 97], 48));
        Assert.False(OrtOcrInferenceSession.HasBatchContract(typeof(float), [-1, 3, 48, -1], typeof(double), [-1, -1, 97], 48));
    }
}
