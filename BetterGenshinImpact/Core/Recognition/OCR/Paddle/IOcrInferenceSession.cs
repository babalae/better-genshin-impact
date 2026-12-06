using System;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace BetterGenshinImpact.Core.Recognition.OCR.Paddle;

/// <summary>
///     OCR 检测 / 识别模型的推理会话抽象（推理后端插件化的落点之一）：
///     任意后端只要提供本接口，就能复用 Det / Rec 的全部预处理与后处理，只有会话实现不同。
///     实现方负责线程安全语义说明：Det / Rec 自带会话锁，Run 内部无需再加锁。
/// </summary>
internal interface IOcrInferenceSession : IDisposable
{
    /// <summary>模型输入节点名。</summary>
    string InputName { get; }

    /// <summary>运行一次推理，按输出节点顺序返回每个输出的形状与数据副本（DML 释放语义下数据必须在锁内拷出）。</summary>
    OcrInferenceResult[] Run(Tensor<float> input);
}

/// <summary>单个输出张量的形状与数据副本。</summary>
internal sealed record OcrInferenceResult(int[] Shape, float[] Data);

/// <summary>ONNX Runtime 会话适配器：Det / Rec 原生路径（含 OpenVINO 等执行提供程序）。</summary>
internal sealed class OrtOcrInferenceSession(InferenceSession session) : IOcrInferenceSession
{
    public string InputName { get; } = session.InputNames[0];

    /// <summary>使用已创建会话的元数据确认 batch 输入与 CTC 输出，无需额外加载模型。</summary>
    internal bool SupportsBatch(int modelHeight)
    {
        var input = session.InputMetadata[InputName];
        var output = session.OutputMetadata[session.OutputNames[0]];
        return session.InputMetadata.Count == 1 && input.IsTensor && output.IsTensor
            && HasBatchContract(input.ElementType, input.Dimensions, output.ElementType, output.Dimensions, modelHeight);
    }

    /// <summary>要求 float32 动态 NCHW 输入及动态 batch 的三维 CTC 概率输出。</summary>
    internal static bool HasBatchContract(Type inputType, int[] inputShape, Type outputType, int[] outputShape, int modelHeight)
        => inputType == typeof(float) && outputType == typeof(float)
            && inputShape is [< 0, 3, var height, < 0] && height == modelHeight
            && outputShape is [< 0, _, > 1];

    public OcrInferenceResult[] Run(Tensor<float> input)
    {
        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            session.Run([NamedOnnxValue.CreateFromTensor(InputName, input)]);
        return results.Select(value =>
        {
            var tensor = value.AsTensor<float>();
            return new OcrInferenceResult(tensor.Dimensions.ToArray(), tensor.ToArray());
        }).ToArray();
    }

    public void Dispose() => session.Dispose();
}
