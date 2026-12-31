using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Model.GameUI;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Helpers.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.GetGridIcons;

/// <summary>
/// Grid 图标识别模型准确率测试：逐个点击物品，对比模型推理结果与 OCR/CV 识别结果
/// </summary>
[SoloTaskInfo(TaskId, "模型准确率测试", Group = "调试", Order = 620, Scopes = SoloTaskScopes.Standalone)]
public class GridIconsAccuracyTestTask : ISoloTask<GridIconsAccuracyTestParam, NoData>
{
    /// <summary>
    /// 任务标识。
    /// </summary>
    public const string TaskId = "grid_icons_accuracy_test";

    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    private readonly ILogger logger = App.GetLogger<GetGridIconsTask>();
    private IInputChannel input => InputHub.Foreground;

    private CancellationToken ct;

    /// <summary>
    /// 最多测试的数量，为空表示不限；在 RunAsync 开头由参数赋值
    /// </summary>
    private int? maxNumToTest;

    /// <summary>
    /// 目标 Grid 界面；在 RunAsync 开头由参数赋值
    /// </summary>
    private GridScreenName gridScreenName;

    /// <summary>
    /// 创建 Grid 图标识别准确率测试任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    public GridIconsAccuracyTestTask(GameRuntime runtime)
    {
        _runtime = runtime;
    }

    /// <summary>
    /// 加载图标识别模型
    /// </summary>
    /// <param name="prototypes">原型向量</param>
    /// <returns>推理会话</returns>
    /// <exception cref="Exception"></exception>
    public static InferenceSession LoadModel(out Dictionary<string, float[]> prototypes)
    {
        #region 加载model
        var session = BgiOnnxFactory.CreateCpuOnlyInferenceSession(BgiOnnxModel.GridIcon);
        try
        {
            var metadata = session.ModelMetadata;

            if (!metadata.CustomMetadataMap.TryGetValue("prefix_list", out string? prefixListJson))
            {
                throw new Exception("模型文件缺少prefix_list");
            }
            List<string> prefixList = System.Text.Json.JsonSerializer.Deserialize<List<string>>(prefixListJson) ?? throw new Exception();   // 不预测前缀
            #endregion
            #region 加载原型向量
            var allLines = File.ReadLines(Global.Absolute(@"Assets\Model\Item\items.csv")).Skip(1);    // 跳过首行列名
            prototypes = new Dictionary<string, float[]>();
            foreach (string line in allLines)
            {
                var columns = line.Split(",").ToArray();
                var bytes = Convert.FromBase64String(columns[1]);
                int totalFloats = bytes.Length / sizeof(float);
                float[] flatData = new float[totalFloats];
                Buffer.BlockCopy(bytes, 0, flatData, 0, bytes.Length);
                prototypes.Add(columns[0], flatData);
            }
            #endregion
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 遍历目标 Grid 界面，逐个统计模型识别的正确率。
    /// </summary>
    /// <param name="param">测试参数</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>测试结束返回 Success，消息中包含测试数量与正确率。</returns>
    public async Task<SoloTaskResult<NoData>> RunAsync(GridIconsAccuracyTestParam param, CancellationToken ct)
    {
        this.ct = ct;
        this.gridScreenName = param.GridName;
        this.maxNumToTest = param.MaxNumToTest;

        switch (this.gridScreenName)
        {
            case GridScreenName.Weapons:
            case GridScreenName.Artifacts:
            case GridScreenName.CharacterDevelopmentItems:
            case GridScreenName.Food:
            case GridScreenName.Materials:
            case GridScreenName.Gadget:
            case GridScreenName.Quest:
            case GridScreenName.PreciousItems:
            case GridScreenName.Furnishings:
                await new ReturnMainUiTask(_runtime).Start(ct);
                await AutoArtifactSalvageTask.OpenInventory(_runtime, this.gridScreenName, this.input, this.logger, this.ct);
                break;
            default:
                logger.LogInformation("{name}暂不支持自动打开，请提前手动打开界面", gridScreenName.GetDescription());
                break;
        }

        using InferenceSession session = LoadModel(out Dictionary<string, float[]> prototypes);

        int count = this.maxNumToTest ?? int.MaxValue;
        double total_acc = 0.0;
        double total_count = 0;

        GridScreen gridScreen = new GridScreen(_runtime, GridParams.Templates[this.gridScreenName], this.logger, this.ct);
        gridScreen.OnAfterTurnToNewPage += GridScreen.DrawItemsAfterTurnToNewPage;
        gridScreen.OnBeforeScroll += () => _runtime.MaskWindowDrawingBoard.ClearAll();
        try
        {
            await foreach ((ImageRegion pageRegion, Rect itemRect) in gridScreen)
            {
                using ImageRegion itemRegion = pageRegion.DeriveCrop(itemRect);
                itemRegion.Click();
                Task task1 = _runtime.Delay(300, ct);

                // 用模型推理得到的结果
                Task<(string?, int)> task2 = Task.Run(() =>
                {
                    using Mat icon = itemRegion.SrcMat.GetGridIcon();
                    return Infer(icon, session, prototypes);
                }, ct);

                await Task.WhenAll(task1, task2);
                (string?, int) result = task2.Result;
                string? predName = result.Item1;
                int predStarNum = result.Item2;

                // 用CV方法得到的结果
                using var ra1 = _runtime.CaptureToRectArea();
                using ImageRegion nameRegion = ra1.DeriveCrop(new Rect((int)(ra1.Width * 0.682), (int)(ra1.Width * 0.0625), (int)(ra1.Width * 0.256), (int)(ra1.Width * 0.03125)));
                var ocrResult = OcrFactory.Paddle.OcrResult(nameRegion.SrcMat);
                string itemName = ocrResult.Text;

                using ImageRegion starRegion = ra1.DeriveCrop(new Rect((int)(ra1.Width * 0.682), (int)(ra1.Width * 0.1823), (int)(ra1.Width * 0.105), (int)(ra1.Width * 0.02345)));
                int itemStarNum = GetGridIconsTask.GetStars(starRegion.SrcMat);

                // 统计结果
                total_count++;
                if (predName == null)
                {
                    logger.LogInformation($"模型没有识别，应为：{itemName}|{itemStarNum}星，❌，正确率{total_acc / total_count:0.00}");
                }
                else if (itemName.Contains(predName) && predStarNum == itemStarNum)
                {
                    total_acc++;
                    logger.LogInformation($"{predName}|{predStarNum}星，✔，正确率{total_acc / total_count:0.00}");
                }
                else
                {
                    logger.LogInformation($"{predName}|{predStarNum}星，应为：{itemName}|{itemStarNum}星，❌，正确率{total_acc / total_count:0.00}");
                }

                count--;
                if (count <= 0)
                {
                    logger.LogInformation("检查次数已耗尽");
                    break;
                }
            }
        }
        finally
        {
            _runtime.MaskWindowDrawingBoard.ClearAll();
        }

        // 汇总本次测试的数量与正确率
        return total_count > 0
            ? SoloTaskResult.Success($"共测试 {total_count} 个物品，正确率{total_acc / total_count:0.00}")
            : SoloTaskResult.Success("没有测试任何物品");
    }

    /// <summary>
    /// 请自行裁剪缩放到125*125尺寸
    /// </summary>
    /// <param name="mat"></param>
    /// <param name="session"></param>
    /// <param name="prototypes"></param>
    /// <returns>(预测名称, 预测星级)</returns>
    /// <exception cref="Exception"></exception>
    public static (string?, int) Infer(Mat mat, InferenceSession session, Dictionary<string, float[]> prototypes)
    {
        if (mat.Size().Width != 125 || mat.Size().Height != 125)
        {
            throw new ArgumentOutOfRangeException(nameof(mat), "输入图像尺寸应为125*125");
        }
        // 用原生 BlobFromImage 归一化：scale=1/255、swapRB，输出 NCHW float 张量。
        using Mat blob = OpenCvSharp.Dnn.CvDnn.BlobFromImage(mat, 1.0 / 255, swapRB: true, crop: false);
        var input = new float[3 * 125 * 125];
        Marshal.Copy(blob.Data, input, 0, input.Length);
        var tensor = new DenseTensor<float>(input, [1, 3, 125, 125]);
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("input_image", tensor) };
        using var results = session.Run(inputs);
        float[] feature_matrix = results[0].AsEnumerable<float>().ToArray();

        PrototypeMatrix flat = GetPrototypeMatrix(prototypes);
        string? pred_name = null;
        double? min2 = null;
        for (int p = 0; p < flat.Names.Length; p++)
        {
            double distance2 = 0;
            ReadOnlySpan<float> row = flat.Data.AsSpan(p * flat.Dim, flat.Dim);
            for (int i = 0; i < flat.Dim; i++)
            {
                double diff = row[i] - feature_matrix[i];
                distance2 += diff * diff;
            }
            if (min2 == null || distance2 < min2)
            {
                min2 = distance2;
                if (min2 < 10 * 10) // todo：负样本距离10直接读取模型
                {
                    pred_name = flat.Names[p];
                }
            }
        }
        if (min2 == null)
        {
            throw new Exception("特征数据为空");
        }
        // min2 = Math.Sqrt(min2.Value);
        int pred_star = results[2].AsEnumerable<float>().ToList().IndexOf(results[2].AsEnumerable<float>().Max());
        return (pred_name, pred_star);
    }

    /// <summary>
    /// 原型字典的扁平矩阵缓存：每次 Infer 都要遍历全部 918 条原型，
    /// 把 string→float[] 的字典预压成连续数组，避免每次重复建表和逐条索引。
    /// </summary>
    private sealed class PrototypeMatrix
    {
        /// <summary>原型名称，按字典枚举顺序。</summary>
        public required string[] Names { get; init; }

        /// <summary>全部原型 embedding 的扁平数组（count × dim）。</summary>
        public required float[] Data { get; init; }

        /// <summary>单条原型的维度。</summary>
        public required int Dim { get; init; }
    }

    /// <summary>以原型字典对象为键的弱引用扁平矩阵缓存。</summary>
    private static readonly ConditionalWeakTable<Dictionary<string, float[]>, PrototypeMatrix> PrototypeMatrixCache = new();

    /// <summary>取得（或在首次调用时构建）原型字典对应的扁平矩阵。</summary>
    private static PrototypeMatrix GetPrototypeMatrix(Dictionary<string, float[]> prototypes)
    {
        return PrototypeMatrixCache.GetValue(prototypes, p =>
        {
            int dim = p.Count == 0 ? 0 : p.Values.First().Length;
            var names = new string[p.Count];
            var data = new float[p.Count * dim];
            int index = 0;
            foreach (KeyValuePair<string, float[]> pair in p)
            {
                names[index] = pair.Key;
                Array.Copy(pair.Value, 0, data, index * dim, dim);
                index++;
            }
            return new PrototypeMatrix { Names = names, Data = data, Dim = dim };
        });
    }
}
