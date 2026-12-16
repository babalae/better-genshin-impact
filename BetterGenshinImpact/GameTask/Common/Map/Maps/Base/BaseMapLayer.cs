using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.Core.Recognition.OpenCv.Model;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

/// <summary>
/// 每层的特征
/// 整图层和分组分层共用，名称、标识、分组与模板匹配的 <see cref="BaseMapLayerByTemplateMatch"/> 含义一致
/// </summary>
public class BaseMapLayer(SceneBaseMap baseMap)
{
    /// <summary>
    /// 可读名称，主要用于日志和诊断
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 稳定唯一标识
    /// </summary>
    public string LayerId { get; set; } = string.Empty;

    /// <summary>
    /// 所属分组的稳定标识
    /// </summary>
    public string LayerGroupId { get; set; } = string.Empty;

    /// <summary>
    /// 层级
    /// </summary>
    public int Floor { get; set; } = 0;

    /// <summary>
    /// 是否为从分组分层清单创建的层。只描述层的组织方式，不限定匹配算法
    /// </summary>
    public bool IsGroupLayer { get; private init; }

    /// <summary>
    /// 分组分层的裁剪范围，整图坐标。特征只来自此范围
    /// </summary>
    public Rect CropRect { get; private init; }

    /// <summary>
    /// 分组分层实际高亮的范围，整图坐标。比裁剪范围小，用于判断点位是否在该层附近
    /// </summary>
    public Rect HighlightRect { get; private init; }

    /// <summary>
    /// 当前层的所有特征
    /// 整图层为 32 位浮点；分组分层保持 8 位存储，需先调用 <see cref="EnsureFeatureLoaded"/>
    /// </summary>
    public Mat TrainDescriptors { get; set; } = new();

    /// <summary>
    /// 当前层的所有特征点，整图坐标
    /// </summary>
    public KeyPoint[] TrainKeyPoints { get; set; } = [];

    /// <summary>
    /// 切割后的特征块
    /// </summary>
    public KeyPointFeatureBlock[][] SplitBlocks { get; set; } = [];

    /// <summary>
    /// 最近一次合并的特征块
    /// </summary>
    private KeyPointFeatureBlock? _lastMergedBlock = null;

    /// <summary>
    /// 分组分层特征的首次加载，结果为是否成功。失败后不再反复读取，整图层为 null
    /// </summary>
    private Lazy<bool>? _groupLayerFeature;

    /// <summary>
    /// 从本地文件加载分层地图信息
    /// 路径 Assets\Map
    /// - Teyvat
    ///     - Teyvat_0_2048_SIFT.kp.bin
    ///     - Teyvat_0_2048_SIFT.mat.png
    ///     - Teyvat_-1_2048_SIFT.kp.bin
    ///     - Teyvat_-1_2048_SIFT.mat.png
    /// </summary>
    /// <param name="baseMap"></param>
    /// <returns></returns>
    public static List<BaseMapLayer> LoadLayers(SceneBaseMap baseMap)
    {
        var layers = new List<BaseMapLayer>();
        var layerDir = Path.Combine(Global.Absolute(@"Assets\Map\"), baseMap.Type.ToString());
        if (!Directory.Exists(layerDir))
        {
            return layers;
        }

        var files = Directory.GetFiles(layerDir);
        var validFiles = files.Where(f => (f.EndsWith(".kp.bin") || f.EndsWith(".mat.png"))
                                          && !f.EndsWith("Teyvat_0_256_SIFT.kp.bin")
                                          && !f.EndsWith("Teyvat_0_256_SIFT.mat.png"));
        // 解析后按 floor 分组，然后按 floor 创建BaseMapLayer
        var groupedFiles = validFiles.GroupBy(file =>
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var parts = fileName.Split('_');
            if (parts.Length < 3)
            {
                throw new Exception($"分层地图数据文件夹中中存在无法解析的文件名: {fileName}");
            }

            return int.TryParse(parts[1], out var floor) ? floor : throw new Exception($"分层地图数据文件夹中中存在无法解析的文件名: {fileName}");
        });

        // 已有分组分层的地图只加载 0 层整图特征，-1、-2 层由分组分层代替
        if (baseMap.GroupLayers.Count > 0)
        {
            groupedFiles = groupedFiles.Where(group => group.Key == 0);
        }

        foreach (var group in groupedFiles)
        {
            var floor = group.Key;
            var layer = new BaseMapLayer(baseMap)
            {
                Floor = floor,
                Name = floor == 0 ? $"{baseMap.Type} 主地图" : $"{baseMap.Type} 楼层 {floor}",
                LayerId = $"{baseMap.Type}_{floor}",
                LayerGroupId = baseMap.Type.ToString()
            };

            // 查找特征文件路径
            var kpFilePath = group.First(f => f.EndsWith(".kp.bin"));
            var matFilePath = group.First(f => f.EndsWith(".mat.png"));

            SpeedTimer speedTimer = new($"加载 {Path.GetFileNameWithoutExtension(kpFilePath)} 地图特征");
            // 加载特征数据
            layer.TrainKeyPoints = FeatureStorageHelper.LoadKeyPointArray(kpFilePath) ?? throw new Exception($"地图数据加载失败，文件: {kpFilePath}");
            speedTimer.Record("特征点");
            layer.TrainDescriptors = FeatureStorageHelper.LoadDescriptorMat(matFilePath) ?? throw new Exception($"地图数据加载失败，文件: {matFilePath}");
            speedTimer.Record("特征描述");

            // 切割特征数据
            if (baseMap.SplitRow > 0 || baseMap.SplitCol > 0)
            {
                layer.SplitBlocks = KeyPointFeatureBlockHelper.SplitFeatures(baseMap.MapSize, baseMap.SplitRow, baseMap.SplitCol, layer.TrainKeyPoints, layer.TrainDescriptors);
                speedTimer.Record("切割特征点");
            }

            speedTimer.DebugPrint();

            layers.Add(layer);
        }

        // 从 0, -1, -2 这样的顺序对这个list排序
        layers.Sort((a, b) =>
        {
            if (a.Floor == b.Floor)
            {
                return 0;
            }

            return a.Floor < b.Floor ? 1 : -1;
        });
        return layers;
    }

    /// <summary>
    /// 从 layers_sift.json 加载分组分层，只读取清单，特征在首次使用时加载
    /// </summary>
    /// <param name="baseMap">清单所属的地图</param>
    /// <returns>分组分层列表。清单不存在或不可用时返回空列表</returns>
    public static IReadOnlyList<BaseMapLayer> LoadGroupLayers(SceneBaseMap baseMap)
    {
        // 目录名属于当前资源格式，加载后统一使用 GroupLayer 命名，不与 SIFT 绑定
        var directory = Path.Combine(Global.Absolute(@"Assets\Map\"), baseMap.Type.ToString(), "layers_sift");
        var manifestPath = Path.Combine(directory, "layers_sift.json");
        if (!File.Exists(manifestPath))
        {
            return [];
        }

        try
        {
            var manifest = JsonConvert.DeserializeObject<GroupLayerManifest>(File.ReadAllText(manifestPath))
                           ?? throw new InvalidDataException("清单为空");
            if (manifest.FormatVersion != GroupLayerManifest.SupportedFormatVersion ||
                manifest.MapType != baseMap.Type.ToString() ||
                manifest.ReferenceWidth != baseMap.MapSize.Width || manifest.ReferenceHeight != baseMap.MapSize.Height)
            {
                throw new InvalidDataException(
                    $"清单版本 {manifest.FormatVersion}、地图 {manifest.MapType}、底图 {manifest.ReferenceWidth}x{manifest.ReferenceHeight} 与当前地图不匹配");
            }

            return manifest.Fragments.Select(fragment => CreateGroupLayer(baseMap, directory, fragment)).ToList();
        }
        catch (Exception e)
        {
            SceneBaseMap.Logger?.LogWarning("[SIFT] {MapType} 的分层地图不可用：{Message}", baseMap.Type, e.Message);
            return [];
        }
    }

    /// <summary>
    /// 根据清单创建一个分组分层，此时不读取特征文件
    /// </summary>
    private static BaseMapLayer CreateGroupLayer(SceneBaseMap baseMap, string directory, GroupLayerFragmentManifest fragment)
    {
        var layer = new BaseMapLayer(baseMap)
        {
            Name = fragment.Name,
            LayerId = fragment.Id,
            LayerGroupId = fragment.GroupId,
            Floor = fragment.Floor,
            IsGroupLayer = true,
            CropRect = new Rect(fragment.CropX, fragment.CropY, fragment.CropWidth, fragment.CropHeight),
            HighlightRect = new Rect(fragment.HighlightX, fragment.HighlightY, fragment.HighlightWidth, fragment.HighlightHeight)
        };
        layer._groupLayerFeature = new Lazy<bool>(() => layer.LoadGroupLayerFeature(
            Path.Combine(directory, fragment.KeyPointFile),
            Path.Combine(directory, fragment.DescriptorFile),
            fragment.FeatureCount));
        return layer;
    }

    /// <summary>
    /// 确保特征已加载。分组分层首次调用时读取文件并一直保留，整图层创建时已加载
    /// </summary>
    /// <returns>特征可用时返回 true。文件缺失或损坏时返回 false，只提示一次</returns>
    public bool EnsureFeatureLoaded() => _groupLayerFeature?.Value ?? true;

    /// <summary>
    /// 读取分组分层的特征，并把裁剪图内的坐标转换为整图坐标
    /// </summary>
    private bool LoadGroupLayerFeature(string keyPointPath, string descriptorPath, int featureCount)
    {
        try
        {
            var keyPoints = FeatureStorageHelper.LoadKeyPointArray(keyPointPath) ?? throw new FileNotFoundException("缺少特征点文件", keyPointPath);
            for (var i = 0; i < keyPoints.Length; i++)
            {
                keyPoints[i].Pt.X += CropRect.X;
                keyPoints[i].Pt.Y += CropRect.Y;
            }

            // 描述子保持 8 位存储，占用为浮点的四分之一，全部分层加载后不到 100 MB
            var descriptors = new Mat(descriptorPath, ImreadModes.Grayscale);
            if (keyPoints.Length != featureCount || descriptors.Rows != featureCount)
            {
                var message = $"特征数量不一致，清单 {featureCount}，特征点 {keyPoints.Length}，描述子 {descriptors.Rows}";
                descriptors.Dispose();
                throw new InvalidDataException(message);
            }

            TrainDescriptors.Dispose();
            (TrainKeyPoints, TrainDescriptors) = (keyPoints, descriptors);
            return true;
        }
        catch (Exception e)
        {
            SceneBaseMap.Logger?.LogWarning("[SIFT] 分层地图 {Name}（{LayerId}）加载失败，已跳过：{Message}", Name, LayerId, e.Message);
            return false;
        }
    }
    
    public static BaseMapLayer LoadLayer(SceneBaseMap baseMap, string kpFilePath, string matFilePath)
    {
        var layer = new BaseMapLayer(baseMap)
        {
            Floor = 0,
            Name = $"{baseMap.Type} 主地图",
            LayerId = $"{baseMap.Type}_0",
            LayerGroupId = baseMap.Type.ToString(),
            TrainKeyPoints = FeatureStorageHelper.LoadKeyPointArray(kpFilePath) ?? throw new Exception($"地图数据加载失败，文件: {kpFilePath}"),
            TrainDescriptors = FeatureStorageHelper.LoadDescriptorMat(matFilePath) ?? throw new Exception($"地图数据加载失败，文件: {matFilePath}")
        };
        return layer;
    }

    /// <summary>
    /// 选择切分后的特征块合并
    /// </summary>
    /// <param name="prevX"></param>
    /// <param name="prevY"></param>
    /// <returns></returns>
    public (KeyPoint[], Mat) ChooseBlocks(float prevX, float prevY)
    {
        if (baseMap.SplitRow <= 0 || baseMap.SplitCol <= 0 || SplitBlocks.Length == 0)
        {
            return (TrainKeyPoints, TrainDescriptors);
        }

        var (cellRow, cellCol) = KeyPointFeatureBlockHelper.GetCellIndex(baseMap.MapSize, baseMap.SplitRow, baseMap.SplitCol, prevX, prevY);
        Debug.WriteLine($"当前坐标({prevX},{prevY})在特征块({cellRow},{cellCol})中");
        // 遮罩和寻路会同时使用同一个地图实例，先取到局部变量，避免特征点和描述子来自不同的块
        var mergedBlock = _lastMergedBlock;
        if (mergedBlock == null || mergedBlock.MergedCenterCellRow != cellRow || mergedBlock.MergedCenterCellCol != cellCol)
        {
            Debug.WriteLine($"---------切换到新的特征块({cellRow},{cellCol})，合并特征点--------");
            mergedBlock = KeyPointFeatureBlockHelper.MergeNeighboringFeatures(SplitBlocks, TrainDescriptors, cellRow, cellCol);
            _lastMergedBlock = mergedBlock;
        }

        return (mergedBlock.KeyPointArray, mergedBlock.Descriptor!);
    }
}