using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.Ncnn;
using BetterGenshinImpact.Core.Recognition.OCR.Engine;
using BetterGenshinImpact.Core.Recognition.OCR.Paddle;
using BetterGenshinImpact.Core.Recognition.ONNX;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Image = SixLabors.ImageSharp.Image;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;

/// <summary>
///     ncnn 后端的端到端推理验证：shim 加载、动态 OCR 模型（det_dyn/rec_dyn）、
///     YOLO 检测（经共享的 YoloBackendShared 解码）。shim 缺失时跳过，不作为失败。
/// </summary>
[Collection("Sequential")]
public class NcnnBackendInferenceTests
{
    private static bool ShimAvailable() => NcnnShim.IsSupported();

    [Fact]
    public void Shim_IsSupported_InStandardNativeLayout()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "ncnn_shim.dll");
        Assert.True(File.Exists(dll), $"ncnn_shim.dll 不在标准原生布局: {dll}");
        Assert.True(ShimAvailable(), "ncnn_shim.dll 存在但加载失败");
    }

    [Fact]
    public void YoloPredictor_Ncnn_DetectsDomainTree()
    {
        if (!ShimAvailable()) return;
        var treeImagePath = Path.Combine(AppContext.BaseDirectory,
            @"Assets\Model\Domain\test_petrified_trees.jpg".Replace('\\', Path.DirectorySeparatorChar));
        if (!File.Exists(treeImagePath)) return;
        using var image = Image.Load<Rgb24>(treeImagePath);

        var paths = NcnnYoloBackendPaths(BgiOnnxModel.BgiTree);
        if (!File.Exists(paths.param) || !File.Exists(paths.bin)) return; // 模型由 ncnn_models 插件分发，未安装时跳过
        var (names, width, height, isClassifier) = YoloOnnxMetadata.GetOrRead(BgiOnnxModel.BgiTree.ModalPath);
        Assert.False(isClassifier);
        using var predictor = new NcnnYoloPredictor(new NcnnShim(),
            paths.param, paths.bin,
            names, width, height, tuning: NcnnTuningSettings.CreateDefault(), gpuIndex: -1, isClassifier: false);
        var result = predictor.Detect(image);
        var boxes = result.ToList();
        Assert.All(boxes, b =>
        {
            Assert.True(b.Bounds.X >= 0 && b.Bounds.Y >= 0);
            Assert.True(b.Confidence is > 0 and <= 1);
        });
    }

    [Fact]
    public void OcrDet_Ncnn_RunsDynamicSquareCanvas()
    {
        if (!ShimAvailable()) return;
        var modelDir = NcnnModelPaths.OcrModelDirectory;
        if (!File.Exists(Path.Combine(modelDir, "det_dyn.param"))) return; // 模型由插件分发，未安装时跳过
        using var det = new NcnnDet(new NcnnShim(), modelDir, OcrVersionConfig.PpOcrV6,
            NcnnTuningSettings.CreateDefault(), gpuIndex: -1);
        // 噪声输入 96x96（≤ limit 960，无需缩放）：画布为内容对齐 32 的最小正方形 96x96
        using var src = new OpenCvSharp.Mat(96, 96, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(128, 64, 32));
        using var pred = det.RunRaw(src, out var contentSize);
        Assert.Equal(new OpenCvSharp.Size(96, 96), pred.Size());
        Assert.Equal(new OpenCvSharp.Size(96, 96), contentSize);
    }

    [Fact]
    public void OcrRec_Ncnn_RunsDynamicWidth()
    {
        if (!ShimAvailable()) return;
        var modelDir = NcnnModelPaths.OcrModelDirectory;
        if (!File.Exists(Path.Combine(modelDir, "rec_dyn.param"))) return; // 模型由插件分发，未安装时跳过
        var labels = PaddleOcrService.PaddleOcrModelType.V6.RecLabel();
        Assert.NotEmpty(labels);
        using var rec = new NcnnRec(new NcnnShim(), modelDir, labels,
            NcnnTuningSettings.CreateDefault(), gpuIndex: -1);
        using var line = new OpenCvSharp.Mat(48, 320, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(128, 64, 32));
        var result = rec.Run(line);
        Assert.True(float.IsFinite(result.Score));
    }

    /// <summary>并行识别两行时各用各的输入，不互相覆盖。用替身让两次推理同时进行，不依赖运行库和模型。</summary>
    [Fact]
    public void OcrRec_Ncnn_ParallelLinesKeepTheirOwnInput()
    {
        var directory = Directory.CreateTempSubdirectory("bgi-ncnn-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "rec_dyn.param"), "");
            File.WriteAllText(Path.Combine(directory, "rec_dyn.bin"), "");
            using var shim = new OverlappingShim();
            var tuning = NcnnTuningSettings.CreateDefault();
            tuning.ParallelSessions = 2;
            using var rec = new NcnnRec(shim, directory, ["a"], tuning, -1);
            using var dark = new OpenCvSharp.Mat(48, 32, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(0));
            using var light = new OpenCvSharp.Mat(48, 32, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(255));
            rec.Run([dark, light]);
            Assert.Equal([-1f, 1f], shim.Inputs.Order());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>等两次推理都开始后才读取输入的替身。</summary>
    private sealed class OverlappingShim : INcnnShim
    {
        /// <summary>等两次推理都开始。</summary>
        private readonly Barrier _barrier = new(2);

        /// <summary>已经建立的会话数量，用作句柄。</summary>
        private int _count;

        /// <summary>各次推理看到的第一个输入值。</summary>
        public ConcurrentBag<float> Inputs { get; } = [];

        /// <inheritdoc />
        public nint Create(NcnnNetOptions options) => Interlocked.Increment(ref _count);

        /// <inheritdoc />
        public void Destroy(nint handle)
        {
        }

        /// <inheritdoc />
        public string[] QueryInputBlobs(nint handle) => ["in0"];

        /// <inheritdoc />
        public string[] QueryOutputBlobs(nint handle) => ["out0"];

        /// <inheritdoc />
        public IReadOnlyList<NcnnOutput> InferEx(nint handle, IReadOnlyList<NcnnInput> inputs, IReadOnlyList<string> outputNames,
            NcnnExtractorOptions? extractor = null)
        {
            Assert.True(_barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
            Inputs.Add(inputs[0].FloatData![0]);
            return [new NcnnOutput(null!, new float[8])];
        }

        /// <inheritdoc />
        public void Dispose() => _barrier.Dispose();
    }

    private static (string param, string bin) NcnnYoloBackendPaths(BetterGenshinImpact.Core.Recognition.ONNX.BgiOnnxModel model)
    {
        var stem = Path.GetFileNameWithoutExtension(model.ModalPath);
        var ncnnDir = NcnnModelPaths.YoloModelDirectory(model);
        return (Path.Combine(ncnnDir, stem + ".param"), Path.Combine(ncnnDir, stem + ".bin"));
    }
}
