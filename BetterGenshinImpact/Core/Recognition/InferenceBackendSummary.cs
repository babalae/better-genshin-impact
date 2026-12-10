using System.Collections.Generic;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.Ncnn;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.Core.Recognition.OCR.Paddle;

namespace BetterGenshinImpact.Core.Recognition;

/// <summary>
///     推理后端的唯一摘要来源：业务实际走哪个后端，首页、设置页与启动日志就显示哪个。
/// </summary>
/// <remarks>
///     历史问题：三处摘要都只读 ONNX 运行时（<see cref="ResolvedInferenceRuntime" />），
///     而 OCR / YOLO 可以被 ncnn 接管。于是出现「设置页选的是 ncnn、实际也在跑 Vulkan，
///     但首页与启动日志都显示 CPU」的错位。
///     本类的判据与业务完全一致：复用 <see cref="InferenceBackendRouter" /> 的路由结果，
///     不另写一套开关判断，避免展示与执行再次分叉。
/// </remarks>
public static class InferenceBackendSummary
{
    /// <summary>ncnn 的计算设备描述，与设置页 ncnn 卡片使用同一措辞。</summary>
    public static string DescribeNcnnDevice(NcnnConfig config)
        => config.ComputeMode == NcnnComputeMode.Cpu
            ? $"CPU · {config.DetTuning.Threads} 线程"
            : $"Vulkan 设备 #{config.GpuIndex} · {config.DetTuning.GpuThreads} 线程";

    /// <summary>OCR 是否由 ncnn 承担（与业务路由同一判据：开关 + PP-OCRv6 产物）。</summary>
    public static bool NcnnHandlesOcr(HardwareAccelerationConfig config)
        => InferenceBackendRouter.ResolveOcr(config, PaddleOcrService.PaddleOcrModelType.V6)
           == InferenceBackendRouter.OcrBackend.Ncnn;

    /// <summary>
    ///     一句话说明业务实际使用的推理后端。完全走 ONNX 时直接给出运行时描述。
    ///     ncnn 只覆盖部分用途时，把另一侧写清楚，避免用户以为全部走 ncnn 或全部走 ONNX。
    /// </summary>
    public static string Describe(HardwareAccelerationConfig config, ResolvedInferenceRuntime runtime)
    {
        var ocr = NcnnHandlesOcr(config);
        var (ready, total) = NcnnYoloBackend.ArtifactCoverage();
        var yolo = config.Ncnn.UseYolo && total > 0 && ready == total;
        if (!ocr && !yolo) return runtime.Description;

        var scope = new List<string>(2);
        if (ocr) scope.Add("OCR");
        if (yolo) scope.Add("YOLO");

        var text = $"ncnn · {DescribeNcnnDevice(config.Ncnn)}（{string.Join(" / ", scope)}）";

        var notes = new List<string>(2);
        if (!ocr) notes.Add($"OCR 走 {runtime.Description}");
        if (!yolo && config.Ncnn.UseYolo) notes.Add(ready == 0 ? "YOLO 走 ONNX" : $"YOLO {ready}/{total} 就绪");
        if (notes.Count > 0) text += " · " + string.Join(" · ", notes);
        return text;
    }
}
