using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BetterGenshinImpact.Core.Recognition.OCR.Engine;
using BetterGenshinImpact.Core.Recognition.OCR.Engine.data;
using BetterGenshinImpact.Core.Recognition.ONNX;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OCR.Paddle;

public class Rec : IOcrRecognizer
{
    public Rec(
        BgiOnnxModel model,
        IReadOnlyList<string> labels,
        OcrVersionConfig config,
        BgiOnnxSessionFactory bgiOnnxFactory)
        : this(labels, config, new OrtOcrInferenceSession(bgiOnnxFactory.CreateInferenceSession(model, true)))
    {
        // 按实际模型的输入、输出契约启用 DirectML batch，不依赖模型版本或注册对象。
        // 固定 batch、非兼容张量布局及 CPU（包括强制 OCR 使用 CPU）仍逐行推理。
        EnableBatchInference = bgiOnnxFactory.Runtime.Engine == InferenceDeviceType.DirectML
            && !bgiOnnxFactory.CpuOcr
            && _session is OrtOcrInferenceSession onnx && onnx.SupportsBatch(Config.Shape.Height);
    }

    /// <summary>注入任意推理会话（任意后端）的构造入口，预处理与解码完全共用。</summary>
    internal Rec(
        IReadOnlyList<string> labels,
        OcrVersionConfig config,
        IOcrInferenceSession session)
    {
        _labels = labels;
        Config = config;
        _session = session;
    }

    private readonly IOcrInferenceSession _session;
    private readonly IReadOnlyList<string> _labels;
    private readonly OcrVersionConfig Config;

    /// <summary>允许同批文字行合并推理，是否补齐宽度由版本配置决定；关闭时逐行推理。</summary>
    internal bool EnableBatchInference { get; set; }

    private readonly object _sessionLock = new();
    private bool _disposed;

    // _labels = File.ReadAllLines(labelFilePath);

    public void Dispose()
    {
        lock (_sessionLock)
        {
            if (_disposed) return;
            _disposed = true;
            _session.Dispose();
        }
    }

    /// <summary>
    ///     Run OCR recognition on multiple images in batches.
    /// </summary>
    /// <param name="srcs">Array of images for OCR recognition.</param>
    /// <param name="batchSize">Size of the batch to run OCR recognition on.</param>
    /// <returns>Array of <see cref="OcrRecognizerResult" /> instances corresponding to OCR recognition results of the images.</returns>
    public OcrRecognizerResult[] Run(Mat[] srcs, int batchSize = 0)
    {
        if (srcs.Length == 0) return [];

        // DirectML 将多行合并后提交给 GPU，默认分组大小不受 CPU 可用逻辑处理器数限制。
        // 默认每组最多 8 行以控制单次输入规模；未启用批量推理时沿用原有分组策略。
        // 显式传入的 batchSize 优先于上述默认值，0 表示使用默认值。
        var defaultBatchSize = EnableBatchInference ? 8 : Math.Min(8, Environment.ProcessorCount);
        var chooseBatchSize = batchSize != 0 ? batchSize : defaultBatchSize;

        return srcs
            .Select((x, i) => (mat: x, i))
            .OrderBy(x => x.mat.Width)
            .Chunk(chooseBatchSize)
            .Select(x => (result: RunMulti(x.Select(x1 => x1.mat).ToArray()), ids: x.Select(x1 => x1.i).ToArray()))
            .SelectMany(x => x.result.Zip(x.ids, (result, i) => (result, i)))
            .OrderBy(x => x.i)
            .Select(x => x.result)
            .ToArray();
    }

    public OcrRecognizerResult Run(Mat src)
    {
        return RunMulti([src]).Single();
    }

    private OcrRecognizerResult[] RunMulti(Mat[] srcs)
    {
        if (srcs.Length == 0) return [];

        for (var i = 0; i < srcs.Length; ++i)
        {
            var src = srcs[i];
            if (src.Empty())
                throw new ArgumentException($"src[{i}] size should not be 0, wrong input picture provided?");
        }

        var modelHeight = Config.Shape.Height;
        var maxWidth = (int)Math.Ceiling(srcs.Max(src =>
        {
            var size = src.Size();
            return 1.0 * size.Width / size.Height * modelHeight;
        }));
        List<IMemoryOwner<float>> owners = [];
        (int[], float[])[] resultTensors;
        try
        {
            var inputs = srcs
                // .AsParallel()
                .Select(src =>
                {
                    Mat? channel3 = default;
                    try
                    {
                        channel3 = src.Channels() switch
                        {
                            4 => src.CvtColor(ColorConversionCodes.BGRA2BGR),
                            1 => src.CvtColor(ColorConversionCodes.GRAY2BGR),
                            3 => src,
                            var x => throw new Exception($"Unexpect src channel: {x}, allow: (1/3/4)")
                        };
                        var result = OcrUtils.ResizeNormImg(channel3, new OcrShape(3, maxWidth, modelHeight),
                            out var owner);
                        lock (owners)
                        {
                            owners.Add(owner);
                        }

                        return result;
                    }
                    finally
                    {
                        // Only dispose Mats created in this scope
                        if (channel3 != null && !ReferenceEquals(channel3, src))
                        {
                            channel3.Dispose();
                        }
                    }
                });

            if (EnableBatchInference && srcs.Length > 1)
            {
                // 元数据只保证动态 batch；补零可能改变模型结果，未声明兼容时只合并连续等宽行。
                var batchInputs = inputs.ToArray();
                var rows = 3 * modelHeight;
                var batches = new List<Tensor<float>>();
                for (var start = 0; start < batchInputs.Length;)
                {
                    var end = batchInputs.Length;
                    if (!Config.AllowBatchPadding)
                    {
                        end = start + 1;
                        while (end < batchInputs.Length && batchInputs[end].Dimensions[3] == batchInputs[start].Dimensions[3]) end++;
                    }
                    var count = end - start;
                    if (count == 1)
                    {
                        batches.Add(batchInputs[start]);
                        start = end;
                        continue;
                    }

                    // 保持原缩放比例和行顺序，合成 NCHW 后一次运行同一个动态会话。
                    var batchWidth = Config.AllowBatchPadding
                        ? batchInputs.Max(input => input.Dimensions[3]) : batchInputs[start].Dimensions[3];
                    var imageLength = rows * batchWidth;
                    var batchOwner = MemoryPool<float>.Shared.Rent(count * imageLength);
                    owners.Add(batchOwner);
                    var batchMemory = batchOwner.Memory[..(count * imageLength)];
                    batchMemory.Span.Clear();
                    for (var i = 0; i < count; i++)
                    {
                        var width = batchInputs[start + i].Dimensions[3];
                        var source = ((DenseTensor<float>)batchInputs[start + i]).Buffer.Span;
                        for (var row = 0; row < rows; row++)
                            source.Slice(row * width, width).CopyTo(batchMemory.Span.Slice(i * imageLength + row * batchWidth, width));
                    }
                    batches.Add(new DenseTensor<float>(batchMemory, [count, 3, modelHeight, batchWidth]));
                    start = end;
                }
                inputs = batches;
            }

            resultTensors = inputs.Select(inputTensor =>
                    {
                        lock (_sessionLock)
                        {
                            ObjectDisposedException.ThrowIf(_disposed, this);
                            // 多线程推理会出现问题，加锁解决。
                            var output = _session.Run(inputTensor)[0];
                            // 因为一个已知bug,dml下输出张量内存在使用完后会被释放掉,锁之外的代码会报错；
                            // OcrInferenceResult 已在锁内拷出数据副本。
                            return (output.Shape, output.Data);
                        }
                    }
                ).ToArray();
        }
        finally
        {
            owners.ForEach(x => { x.Dispose(); });
        }

        return resultTensors.SelectMany(resultTensor =>
        {
            var resultArray = resultTensor.Item2;
            var resultShape = resultTensor.Item1;
            var labelCount = resultShape[2];
            var charCount = resultShape[1];

            return Enumerable.Range(0, resultShape[0])
                .Select(i =>
                {
                    StringBuilder sb = new();
                    var lastIndex = 0;
                    float score = 0;
                    var batchOffset = i * charCount * labelCount;
                    for (var n = 0; n < charCount; ++n)
                    {
                        var rowOffset = batchOffset + n * labelCount;
                        // 向量化扫描概率行；字符映射、空白去重及置信度计算保持原样。
                        var (maxVal, maxIndex) = OcrArgMax.Find(resultArray.AsSpan(rowOffset, labelCount));

                        if (maxIndex > 0 && !(n > 0 && maxIndex == lastIndex))
                        {
                            score += maxVal;
                            sb.Append(OcrUtils.GetLabelByIndex(maxIndex, _labels));
                        }

                        lastIndex = maxIndex;
                    }

                    var text = sb.ToString();
                    return new OcrRecognizerResult(text, text.Length > 0 ? score / text.Length : 0);
                })
                .ToArray();
        }).ToArray();
    }

    public string GetConfigName => Config.Name;
}
