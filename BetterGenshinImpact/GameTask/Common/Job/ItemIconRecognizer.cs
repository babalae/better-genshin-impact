using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.GetGridIcons;
using BetterGenshinImpact.Service;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.VisualBasic.FileIO;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 物品图标 ONNX 匹配候选。
/// </summary>
/// <param name="Name">候选名称。</param>
/// <param name="Score">匹配分数。</param>
/// <param name="QualityLevel">候选稀有度；未知或不支持时为 -1。</param>
internal sealed record ItemIconCandidate(string Name, double Score, int QualityLevel)
{
    /// <summary>
    /// 无有效匹配时的空候选。
    /// </summary>
    public static readonly ItemIconCandidate Empty = new(string.Empty, double.MinValue, -1);
}

/// <summary>
/// 物品图标识别器。实现类持有 ONNX 会话等重资源，
/// 由 <see cref="ItemIconRecognizerFactory"/> 创建新实例，调用方负责用完 Dispose。
/// </summary>
public interface IItemIconRecognizer : IDisposable
{
    string? Recognize(Mat icon);
}

/// <summary>
/// 物品图标识别器工厂。按指定模式创建识别器新实例。
/// </summary>
public static class ItemIconRecognizerFactory
{
    /// <summary>
    /// 按当前全局设置（OtherConfig.ItemIconRecognitionMode）创建识别器。
    /// </summary>
    public static IItemIconRecognizer CreateConfigured()
    {
        // 静态工厂没有创建方可以传参，暂时读配置根（见 task-context-removal.md 第 5 节）
        return Create(ConfigService.Config!.OtherConfig.ItemIconRecognitionMode);
    }

    /// <summary>
    /// 创建指定模式的识别器新实例；调用方负责用完 Dispose。
    /// </summary>
    public static IItemIconRecognizer Create(ItemIconRecognitionMode mode)
    {
        return mode switch
        {
            ItemIconRecognitionMode.GridIcon => new GridIconRecognizer(),
            ItemIconRecognitionMode.Item => new ItemRecognizer(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "不支持的物品图标识别模式")
        };
    }
}

internal sealed class GridIconRecognizer : IItemIconRecognizer
{
    private readonly InferenceSession _session;
    private readonly Dictionary<string, float[]> _prototypes;

    public GridIconRecognizer()
    {
        _session = GridIconsAccuracyTestTask.LoadModel(out _prototypes);
    }

    public string? Recognize(Mat icon)
    {
        return GridIconsAccuracyTestTask.Infer(icon, _session, _prototypes).Item1;
    }

    public void Dispose()
    {
        _session.Dispose();
    }
}

internal sealed class ItemRecognizer : IItemIconRecognizer
{
    private const int InputSize = 125;
    private const double MatchThreshold = 0.75;

    private readonly InferenceSession _session;
    private readonly List<IconPrototype> _prototypes;

    /// <summary>复用输入缓冲，避免每次识别都重新分配 125×125×3 的 float 数组。</summary>
    private readonly float[] _inputBuffer = new float[3 * InputSize * InputSize];

    /// <summary>全部原型 embedding 的扁平矩阵（原型数 × 维度）。</summary>
    private readonly float[] _prototypeMatrix = [];

    /// <summary>单条原型 embedding 的维度。</summary>
    private readonly int _embeddingSize;

    /// <summary>
    /// 从原型表加载的图标特征。
    /// </summary>
    /// <param name="Name">显示名称。</param>
    /// <param name="QualityLevel">圣遗物稀有度；非圣遗物为 -1。</param>
    /// <param name="IsRelic">是否为圣遗物。</param>
    /// <param name="Embedding">图标特征向量。</param>
    private sealed record IconPrototype(string Name, int QualityLevel, bool IsRelic, float[] Embedding);

    /// <summary>
    /// 初始化物品图标模型和原型表。
    /// </summary>
    public ItemRecognizer()
    {
        _session = BgiOnnxFactory.CreateCpuOnlyInferenceSession(BgiOnnxModel.ItemIcon);
        try
        {
            _prototypes = LoadIconPrototypes();
            _embeddingSize = _prototypes.Count == 0 ? 0 : _prototypes[0].Embedding.Length;
            _prototypeMatrix = new float[_prototypes.Count * _embeddingSize];
            for (int i = 0; i < _prototypes.Count; i++)
            {
                Array.Copy(_prototypes[i].Embedding, 0, _prototypeMatrix, i * _embeddingSize, _embeddingSize);
            }
        }
        catch
        {
            _session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 返回物品图标模型的最高分匹配结果。
    /// </summary>
    /// <param name="mat">125×125 的 BGR 图标图像。</param>
    /// <returns>最高分图标候选。</returns>
    /// <exception cref="ArgumentOutOfRangeException">图标尺寸不是 125×125。</exception>
    private ItemIconCandidate Match(Mat mat)
    {
        if (mat.Size().Width != InputSize || mat.Size().Height != InputSize)
        {
            throw new ArgumentOutOfRangeException(nameof(mat), $"输入图标尺寸必须为 {InputSize}x{InputSize}。");
        }

        // 用原生 BlobFromImage 做与 (p/255 - 0.5) / 0.5 等价的归一化：
        // (p - 127.5) / 127.5，swapRB 转成 RGB，输出 NCHW float 张量。
        FillInputBuffer(mat, _inputBuffer);
        var tensor = new DenseTensor<float>(_inputBuffer, [1, 3, InputSize, InputSize]);

        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("input_image", tensor) };
        using var results = _session.Run(inputs);
        var embedding = results.First(r => r.Name == "embedding");
        float[] feature = embedding.AsEnumerable<float>().ToArray();
        NormalizeVectorInPlace(feature, "物品图标模型特征向量");

        return MatchPrototypes(feature);
    }

    /// <summary>
    /// 把 125×125 BGR 图标转成 BlobFromImage 归一化的 NCHW float 缓冲（供 Match 使用）。
    /// </summary>
    /// <param name="mat">125×125 的 BGR 图标图像。</param>
    /// <param name="buffer">长度为 3×125×125 的复用缓冲。</param>
    internal static void FillInputBuffer(Mat mat, float[] buffer)
    {
        using Mat blob = OpenCvSharp.Dnn.CvDnn.BlobFromImage(mat, 1.0 / 127.5, new Size(InputSize, InputSize),
            new Scalar(127.5, 127.5, 127.5), swapRB: true, crop: false);
        Marshal.Copy(blob.Data, buffer, 0, buffer.Length);
    }

    /// <summary>
    /// 在扁平化后的原型矩阵中逐行做点积（两侧都已 L2 归一化，点积即余弦相似度），
    /// 返回最高分候选（在全部原型中取最高分）。
    /// </summary>
    /// <param name="feature">已归一化的模型特征向量。</param>
    /// <returns>最高分图标候选。</returns>
    private ItemIconCandidate MatchPrototypes(float[] feature)
    {
        int count = _embeddingSize == 0 ? 0 : _prototypeMatrix.Length / _embeddingSize;
        double bestScore = double.MinValue;
        int bestIndex = -1;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<float> row = _prototypeMatrix.AsSpan(i * _embeddingSize, _embeddingSize);
            double score = 0;
            for (int j = 0; j < _embeddingSize; j++)
            {
                score += row[j] * feature[j];
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        if (bestIndex < 0)
        {
            return ItemIconCandidate.Empty;
        }

        IconPrototype prototype = _prototypes[bestIndex];
        return new ItemIconCandidate(prototype.Name, bestScore, prototype.IsRelic ? prototype.QualityLevel : -1);
    }

    public string? Recognize(Mat icon)
    {
        var candidate = Match(icon);
        return candidate.Score >= MatchThreshold ? candidate.Name : null;
    }

    public void Dispose()
    {
        _session.Dispose();
    }

    /// <summary>
    /// 从当前图标原型 CSV 加载图标特征。
    /// </summary>
    /// <returns>图标原型列表。</returns>
    private static List<IconPrototype> LoadIconPrototypes()
    {
        using var parser = new TextFieldParser(Global.Absolute(@"Assets\Model\ItemV2\item.csv"), Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");

        var headers = parser.ReadFields();
        if (headers == null)
        {
            throw new InvalidDataException("ItemV2/item.csv 为空或缺少表头行。");
        }
        int nameIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "item_name", StringComparison.OrdinalIgnoreCase));
        int itemClassIdIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "item_class_id", StringComparison.OrdinalIgnoreCase));
        int qualityLevelIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "quality_level", StringComparison.OrdinalIgnoreCase));
        int embeddingIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "embedding", StringComparison.OrdinalIgnoreCase));

        if (nameIndex < 0 || itemClassIdIndex < 0 || qualityLevelIndex < 0 || embeddingIndex < 0)
        {
            throw new InvalidDataException("ItemV2/item.csv 缺少必要字段：item_name、item_class_id、quality_level 或 embedding。");
        }

        List<IconPrototype> prototypes = [];
        while (!parser.EndOfData)
        {
            var columns = parser.ReadFields();
            if (columns == null)
            {
                continue;
            }

            if (columns.Length <= Math.Max(Math.Max(nameIndex, itemClassIdIndex), Math.Max(qualityLevelIndex, embeddingIndex)))
            {
                throw new InvalidDataException("ItemV2/item.csv 存在字段数量不足的数据行。");
            }
            prototypes.Add(ParseIconPrototype(columns, nameIndex, itemClassIdIndex, qualityLevelIndex, embeddingIndex));
        }

        return prototypes;
    }

    /// <summary>
    /// 将 CSV 行解析为图标原型。
    /// </summary>
    /// <param name="columns">CSV 当前行字段。</param>
    /// <param name="nameIndex">名称列索引。</param>
    /// <param name="itemClassIdIndex">分类列索引。</param>
    /// <param name="qualityLevelIndex">稀有度列索引。</param>
    /// <param name="embeddingIndex">embedding 列索引。</param>
    /// <returns>图标原型。</returns>
    private static IconPrototype ParseIconPrototype(string[] columns, int nameIndex, int itemClassIdIndex, int qualityLevelIndex, int embeddingIndex)
    {
        string name = columns[nameIndex].Trim();
        string classId = columns[itemClassIdIndex].Trim();
        bool isRelic = classId.StartsWith("relic:", StringComparison.OrdinalIgnoreCase);
        int qualityLevel = isRelic && int.TryParse(columns[qualityLevelIndex].Trim(), out var parsedQualityLevel)
            ? parsedQualityLevel
            : -1;
        string embedding = columns[embeddingIndex].Trim();
        var bytes = Convert.FromBase64String(embedding);
        int totalFloats = bytes.Length / sizeof(float);
        float[] flatData = new float[totalFloats];
        Buffer.BlockCopy(bytes, 0, flatData, 0, bytes.Length);
        NormalizeVectorInPlace(flatData, $"物品图标原型向量 {name}");
        return new IconPrototype(name, qualityLevel, isRelic, flatData);
    }

    /// <summary>
    /// 对向量做 L2 归一化。
    /// </summary>
    /// <param name="vector">待归一化的向量。</param>
    /// <param name="name">异常消息中的向量名称。</param>
    /// <exception cref="InvalidDataException">向量 L2 范数为 0。</exception>
    private static void NormalizeVectorInPlace(float[] vector, string name)
    {
        double norm2 = 0;
        foreach (float value in vector)
        {
            norm2 += (double)value * value;
        }

        double norm = Math.Sqrt(norm2);
        if (norm <= 1e-12)
        {
            throw new InvalidDataException($"{name} 的 L2 范数为 0。");
        }

        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }
    }
}
