using BetterGenshinImpact.Core.Recognition.OCR.Paddle;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests.OCRTests;

/// <summary>验证真实预处理和 batch 装配的维度、补边及原输入顺序，不加载 OCR 模型。</summary>
public class RecBatchTests
{
    /// <summary>不同宽度的文字行合并一次运行，右侧补零，输出恢复为调用方顺序。</summary>
    [Fact]
    public void BatchesLinesWithRightPaddingAndPreservesOrder()
    {
        var session = new Session();
        using var rec = new Rec(["短", "中", "长"],
            PaddleOcrService.PaddleOcrModelType.V6.RecognitionVersion, session) { EnableBatchInference = true };
        using var wide = new Mat(48, 24, MatType.CV_8UC3, Scalar.White);
        using var narrow = new Mat(48, 8, MatType.CV_8UC3, Scalar.White);
        using var middle = new Mat(48, 16, MatType.CV_8UC3, Scalar.White);
        var results = rec.Run([wide, narrow, middle], batchSize: 3);
        Assert.Equal(1, session.Calls);
        Assert.Equal(new[] { 3, 3, 48, 24 }, session.Shape);
        Assert.Equal(new[] { "长", "短", "中" }, results.Select(result => result.Text));
        Assert.All(results, result => Assert.Equal(0.9f, result.Score));
        foreach (var (batch, width) in new[] { (0, 8), (1, 16), (2, 24) })
            for (var row = 0; row < 3 * 48; row++)
            {
                var offset = batch * 3 * 48 * 24 + row * 24;
                for (var x = 0; x < width; x++) Assert.InRange(session.Input[offset + x], 0.999f, 1.001f);
                for (var x = width; x < 24; x++) Assert.Equal(0f, session.Input[offset + x]);
            }
    }

    /// <summary>单行不会被扩成多行，空输入不会调用原生推理。</summary>
    [Fact]
    public void SingleAndEmptyInputsKeepTheirOriginalShape()
    {
        var session = new Session();
        using var rec = new Rec(["短", "中", "长"],
            PaddleOcrService.PaddleOcrModelType.V6.RecognitionVersion, session) { EnableBatchInference = true };
        Assert.Empty(rec.Run(Array.Empty<Mat>(), batchSize: 1));
        Assert.Equal(0, session.Calls);
        using var image = new Mat(48, 8, MatType.CV_8UC3, Scalar.White);
        Assert.Equal("短", rec.Run(image).Text);
        Assert.Equal(new[] { 1, 3, 48, 8 }, session.Shape);
        Assert.Equal(1, session.Calls);
    }

    /// <summary>显式指定每批八行，验证跨批次后文字、顺序和临界置信度仍与逐行一致。</summary>
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(8)] [InlineData(9)] [InlineData(17)]
    public void MatchesSequentialAcrossBatchBoundaries(int lineCount)
    {
        var batchSession = new ContentSession();
        var sequentialSession = new ContentSession();
        var config = PaddleOcrService.PaddleOcrModelType.V6.RecognitionVersion;
        using var batch = new Rec(["暗", "中", "亮"], config, batchSession) { EnableBatchInference = true };
        using var sequential = new Rec(["暗", "中", "亮"], config, sequentialSession);
        var inputs = Enumerable.Range(0, lineCount)
            .Select(i => new Mat(48, 8 + (lineCount - i) * 7, MatType.CV_8UC3, Scalar.All(i % 3 * 127)))
            .ToArray();
        try
        {
            var expected = sequential.Run(inputs, batchSize: 8);
            var actual = batch.Run(inputs, batchSize: 8);
            Assert.Equal(expected.Select(result => result.Text), actual.Select(result => result.Text));
            Assert.Equal(expected.Select(result => result.Score), actual.Select(result => result.Score));
            Assert.Equal((lineCount + 7) / 8, batchSession.Calls);
            Assert.Equal(lineCount, sequentialSession.Calls);
        }
        finally
        {
            foreach (var input in inputs) input.Dispose();
        }
    }

    /// <summary>单独验证批量推理的默认分组：九行分为八行和一行，不依赖 CPU 核数。</summary>
    [Fact]
    public void DefaultBatchSizeGroupsNineLinesAsEightAndOne()
    {
        var session = new ContentSession();
        using var rec = new Rec(["暗", "中", "亮"],
            PaddleOcrService.PaddleOcrModelType.V6.RecognitionVersion, session) { EnableBatchInference = true };
        using var image = new Mat(48, 8, MatType.CV_8UC3, Scalar.White);
        var results = rec.Run(Enumerable.Repeat(image, 9).ToArray());
        Assert.Equal(9, results.Length);
        Assert.Equal(2, session.Calls);
        Assert.Equal(new[] { 8, 1 }, session.Shapes.Select(shape => shape[0]));
    }

    /// <summary>显式批量大小优先于默认值，支持每批一行或超过默认八行。</summary>
    [Theory]
    [InlineData(1, 9)] [InlineData(3, 3)] [InlineData(16, 1)]
    public void HonorsExplicitBatchSize(int batchSize, int expectedCalls)
    {
        var session = new ContentSession();
        using var rec = new Rec(["暗", "中", "亮"],
            PaddleOcrService.PaddleOcrModelType.V6.RecognitionVersion, session) { EnableBatchInference = true };
        using var image = new Mat(48, 8, MatType.CV_8UC3, Scalar.White);
        var results = rec.Run(Enumerable.Repeat(image, 9).ToArray(), batchSize: batchSize);
        Assert.Equal(expectedCalls, session.Calls);
        Assert.Equal(9, results.Length);
        Assert.All(results, result => Assert.Equal("亮", result.Text));
        Assert.All(session.Shapes, shape => Assert.InRange(shape[0], 1, batchSize));
    }

    /// <summary>未声明补零兼容时只合并等宽输入，原始像素和输出顺序仍与逐行一致。</summary>
    [Fact]
    public void GroupsEqualWidthsWithoutPaddingWhenNotDeclared()
    {
        var batchSession = new ContentSession();
        var config = PaddleOcrService.PaddleOcrModelType.V6.RecognitionVersion with { AllowBatchPadding = false };
        using var batch = new Rec(["暗", "中", "亮"], config, batchSession) { EnableBatchInference = true };
        using var sequential = new Rec(["暗", "中", "亮"], config, new ContentSession());
        var inputs = new[] { 24, 8, 16, 24, 8 }
            .Select((width, i) => new Mat(48, width, MatType.CV_8UC3, Scalar.All(i % 3 * 127))).ToArray();
        try
        {
            var expected = sequential.Run(inputs, batchSize: 8);
            var actual = batch.Run(inputs, batchSize: 8);
            Assert.Equal(expected, actual);
            Assert.Equal(3, batchSession.Calls);
            Assert.Equal(new[] { 2, 3, 48, 8 }, batchSession.Shapes[0]);
            Assert.Equal(new[] { 1, 3, 48, 16 }, batchSession.Shapes[1]);
            Assert.Equal(new[] { 2, 3, 48, 24 }, batchSession.Shapes[2]);
        }
        finally
        {
            foreach (var input in inputs) input.Dispose();
        }
    }

    /// <summary>从每行真实输入像素决定输出字符，检测拼接、补边及批次重排是否改变内容。</summary>
    private sealed class ContentSession : IOcrInferenceSession
    {
        /// <summary>固定测试输入名称。</summary>
        public string InputName => "input";
        /// <summary>本次识别提交的推理次数。</summary>
        internal int Calls { get; private set; }
        /// <summary>逐次捕获实际提交的形状，以核对未补边的等宽分组。</summary>
        internal List<int[]> Shapes { get; } = [];
        /// <summary>为每行返回不同字符及过滤阈值附近的概率。</summary>
        public OcrInferenceResult[] Run(Tensor<float> input)
        {
            Calls++;
            Shapes.Add(input.Dimensions.ToArray());
            var batch = input.Dimensions[0];
            var data = ((DenseTensor<float>)input).Buffer.Span;
            var imageLength = data.Length / batch;
            var output = new float[batch * 4];
            for (var i = 0; i < batch; i++)
            {
                var pixel = data[i * imageLength];
                var label = pixel < -0.5f ? 1 : pixel > 0.5f ? 3 : 2;
                output[i * 4 + label] = 0.48f + label * 0.01f;
            }
            return [new OcrInferenceResult([batch, 1, 4], output)];
        }
        /// <summary>测试会话不持有原生资源。</summary>
        public void Dispose() { }
    }

    /// <summary>捕获实际输入并为每个 batch 位置返回不同字符，用于检查排序恢复。</summary>
    private sealed class Session : IOcrInferenceSession
    {
        /// <summary>测试输入名称。</summary>
        public string InputName => "input";
        /// <summary>累计推理次数。</summary>
        internal int Calls { get; private set; }
        /// <summary>最后一次实际输入尺寸。</summary>
        internal int[] Shape { get; private set; } = [];
        /// <summary>最后一次实际输入数据快照。</summary>
        internal float[] Input { get; private set; } = [];
        /// <summary>返回每个 batch 对应的单字符概率，不依赖模型文件。</summary>
        public OcrInferenceResult[] Run(Tensor<float> input)
        {
            Calls++;
            Shape = input.Dimensions.ToArray();
            Input = input.ToArray();
            var output = new float[Shape[0] * 4];
            for (var i = 0; i < Shape[0]; i++) output[i * 4 + i + 1] = 0.9f;
            return [new OcrInferenceResult([Shape[0], 1, 4], output)];
        }
        /// <summary>没有原生资源需要释放。</summary>
        public void Dispose() { }
    }
}
