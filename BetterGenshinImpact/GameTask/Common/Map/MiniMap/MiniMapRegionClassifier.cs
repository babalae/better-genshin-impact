using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Newtonsoft.Json;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

/// <summary>小地图区域分类器。输入小地图，按概率返回最可能的地图或指定地图内的搜索范围，不涉及特征匹配。</summary>
internal sealed class MiniMapRegionClassifier
{
    /// <summary>类别映射文件。</summary>
    private const string RoutesPath = @"Assets\Model\Map\minimap_routes.json";

    /// <summary>模型输入边长。</summary>
    private const int InputSize = 128;

    /// <summary>全局共用的实例。资源缺失或不匹配时为 null，只在首次使用时加载并提示一次。</summary>
    private static readonly Lazy<MiniMapRegionClassifier?> SharedLazy = new(TryLoad);

    /// <summary>CPU 推理会话，可并发调用。</summary>
    private readonly InferenceSession _session;

    /// <summary>各类别的搜索范围，顺序与模型输出一致。</summary>
    private readonly MiniMapRegion[] _regions;

    /// <summary>加载模型和映射，两者不匹配时抛出异常。</summary>
    private MiniMapRegionClassifier()
    {
        var routes = JsonConvert.DeserializeObject<MiniMapRoutes>(File.ReadAllText(Global.Absolute(RoutesPath)))
                     ?? throw new InvalidDataException("类别映射文件为空");
        SurfaceGrid = routes.SurfaceGrid;
        _regions = routes.Classes.Select(key => CreateRegion(key, routes)).ToArray();

        // 分类只在没有上一个点位时执行，耗时远小于特征匹配，用单线程避免线程池空转
        _session = BgiOnnxFactory.CreateCpuOnlyInferenceSession(BgiOnnxModel.MiniMapClassify, options =>
        {
            options.IntraOpNumThreads = 1;
            options.InterOpNumThreads = 1;
        });

        // 类别顺序决定搜索范围，与模型不一致时不能使用。names 的格式为 {0: 'a', 1: 'b'}
        var names = Regex.Matches(_session.ModelMetadata.CustomMetadataMap["names"], @"\d+:\s*'([^']*)'")
            .Select(match => match.Groups[1].Value);
        if (!names.SequenceEqual(routes.Classes))
        {
            _session.Dispose();
            throw new InvalidDataException("分类模型与类别映射文件的类别不一致");
        }
    }

    /// <summary>全局共用的实例。资源缺失或不匹配时为 null。</summary>
    public static MiniMapRegionClassifier? Shared => SharedLazy.Value;

    /// <summary>地表格号的划分方式，使用前需与地图核对。</summary>
    public MiniMapSurfaceGrid SurfaceGrid { get; }

    /// <summary>指定地图是否有多个分区。只有一个分区时分类没有意义。</summary>
    public bool HasMultipleRegions(MapTypes mapType) => _regions.Count(region => region.MapType == mapType) > 1;

    /// <summary>返回当前地图内概率最高的若干分区，按概率从高到低排列。</summary>
    /// <param name="miniMap">小地图外接正方形，BGR 三通道。</param>
    /// <param name="mapType">当前地图。先按地图过滤再取前几名，避免名额被其他地图占用。</param>
    /// <param name="count">返回数量。</param>
    public IReadOnlyList<MiniMapRegion> Classify(Mat miniMap, MapTypes mapType, int count)
    {
        var probabilities = Predict(miniMap);
        return _regions
            .Select((region, index) => (Region: region, Probability: probabilities[index]))
            .Where(item => item.Region.MapType == mapType)
            .OrderByDescending(item => item.Probability)
            .Take(count)
            .Select(item => item.Region)
            .ToList();
    }

    /// <summary>返回最可能的若干张地图，按概率从高到低排列。地图的概率是它全部分区的概率之和。</summary>
    /// <param name="miniMap">小地图外接正方形，BGR 三通道。</param>
    /// <param name="count">返回数量。</param>
    public IReadOnlyList<MapTypes> ClassifyMaps(Mat miniMap, int count)
    {
        var probabilities = Predict(miniMap);
        return _regions
            .Select((region, index) => (region.MapType, Probability: probabilities[index]))
            .GroupBy(item => item.MapType)
            .OrderByDescending(group => group.Sum(item => item.Probability))
            .Take(count)
            .Select(group => group.Key)
            .ToList();
    }

    /// <summary>执行一次推理，返回各类别的概率，顺序与 <see cref="_regions"/> 一致。</summary>
    /// <param name="miniMap">小地图外接正方形，BGR 三通道。</param>
    private float[] Predict(Mat miniMap)
    {
        // 与训练数据一致：圆外填黑，按面积插值缩放，RGB 通道，像素值归一化到 0～1
        using var mask = new Mat(miniMap.Size(), MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(mask, miniMap.Width / 2, miniMap.Height / 2, miniMap.Width / 2, Scalar.White, -1);
        using var masked = new Mat(miniMap.Size(), miniMap.Type(), Scalar.Black);
        miniMap.CopyTo(masked, mask);
        using var resized = new Mat();
        Cv2.Resize(masked, resized, new Size(InputSize, InputSize), interpolation: InterpolationFlags.Area);
        using var blob = OpenCvSharp.Dnn.CvDnn.BlobFromImage(resized, 1.0 / 255, swapRB: true, crop: false);

        var input = new float[3 * InputSize * InputSize];
        Marshal.Copy(blob.Data, input, 0, input.Length);
        using var results = _session.Run(
        [
            NamedOnnxValue.CreateFromTensor("images", new DenseTensor<float>(input, [1, 3, InputSize, InputSize]))
        ]);

        // 输出已是概率，无需再做 Softmax
        return results[0].AsEnumerable<float>().ToArray();
    }

    /// <summary>将类别映射转换为搜索范围，合并类展开全部成员。</summary>
    private static MiniMapRegion CreateRegion(string classKey, MiniMapRoutes routes)
    {
        if (routes.SurfaceGrid.Cells.TryGetValue(classKey, out var cells))
        {
            return new MiniMapRegion(classKey, MapTypesExtensions.ParseFromName(routes.SurfaceGrid.MapType), cells, []);
        }

        // 同一类别的成员都在同一张地图上
        var members = routes.Routes[classKey].Members;
        var mapType = members[0].MapType ?? throw new InvalidDataException($"类别 {classKey} 缺少地图或地表格号");
        var layers = members
            .Where(member => member.GroupId != null)
            .SelectMany(member => member.Floors.Select(floor => (member.GroupId!, floor.Floor)))
            .ToList();
        return new MiniMapRegion(classKey, MapTypesExtensions.ParseFromName(mapType), [], layers);
    }

    /// <summary>加载失败时停用分类，定位改走全图匹配。</summary>
    private static MiniMapRegionClassifier? TryLoad()
    {
        try
        {
            return new MiniMapRegionClassifier();
        }
        catch (Exception e)
        {
            SceneBaseMap.Logger?.LogWarning("小地图区域分类不可用，将使用全图匹配：{Message}", e.Message);
            return null;
        }
    }
}
