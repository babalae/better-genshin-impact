using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using BetterGenshinImpact.Core.Config;

namespace BetterGenshinImpact.Core.Recognition.ONNX;

/// <summary>
/// 已注册的 ONNX 模型。编译缓存（TensorRT / OpenVINO 执行提供程序）由 <see cref="ResolvedInferenceRuntime.GetCachePath"/>
/// 按模型内容和运行库指纹统一放在 Data/Cache/Inference，模型本身不再持有缓存目录
/// </summary>
public class BgiOnnxModel
{
    private static readonly List<BgiOnnxModel> RegisteredModels = [];
    public string Name { get; private init; }
    public string ModelRelativePath { get; private init; }
    public string ModalPath => Global.Absolute(ModelRelativePath);

    #region 模型注册

    // 模型注册在这里，这样可以方便预先对模型预热和缓存管理等操作，避免冲突。
    // 硬编码虽然不那么优雅，但是也没想到什么好的解决办法
    /// <summary>
    /// yap文字识别
    /// </summary>
    public static readonly BgiOnnxModel YapModelTraining =
        Register("YapModelTraining", @"Assets\Model\Yap\model_training.onnx");

    /// <summary>
    /// 钓鱼模型
    /// </summary>
    public static readonly BgiOnnxModel BgiFish = Register("BgiFish", @"Assets\Model\Fish\bgi_fish.onnx");

    /// <summary>
    /// 秘境中古树
    /// </summary>
    public static readonly BgiOnnxModel BgiTree = Register("BgiTree", @"Assets\Model\Domain\bgi_tree.onnx");

    /// <summary>
    /// 用于捡东西等的大世界模型
    /// </summary>
    public static readonly BgiOnnxModel BgiWorld = Register("BgiWorld", @"Assets\Model\World\bgi_world.onnx");

    /// <summary>
    /// 矿物识别模型
    /// </summary>
    public static readonly BgiOnnxModel BgiMine = Register("BgiMine", @"Assets\Model\Mine\bgi_mine.onnx");

    /// <summary>
    /// 角色识别
    /// </summary>
    public static readonly BgiOnnxModel BgiAvatarSide =
        Register("BgiAvatarSide", @"Assets\Model\Common\avatar_side_classify_sim.onnx");

    /// <summary>
    /// Q技能冷却分类模型
    /// </summary>
    public static readonly BgiOnnxModel BgiQClassify =
        Register("BgiQClassify", @"Assets\Model\Common\q_classify_sim.onnx");

    /// <summary>
    /// E技能就绪分类模型
    /// </summary>
    public static readonly BgiOnnxModel BgiEClassify =
        Register("BgiEClassify", @"Assets\Model\Common\e_classify_sim.onnx");

    /// <summary>
    /// 队伍配置角色头像识别模型
    /// </summary>
    public static readonly BgiOnnxModel AvatarGridIcon =
        Register("AvatarGridIcon", @"Assets\Model\AvatarGridIcon\avatar.onnx");

    /// <summary>
    /// 物品网格图标识别模型，固定使用 CPU。
    /// </summary>
    public static readonly BgiOnnxModel GridIcon =
        Register("GridIcon", @"Assets\Model\Item\gridIcon.onnx");

    /// <summary>
    /// 物品图标识别模型，固定使用 CPU。
    /// </summary>
    public static readonly BgiOnnxModel ItemIcon =
        Register("ItemIcon", @"Assets\Model\ItemV2\item.onnx");

    /// <summary>
    /// 小地图区域分类模型，固定使用 CPU。与 minimap_routes.json 成对更新。
    /// </summary>
    public static readonly BgiOnnxModel MiniMapClassify =
        Register("MiniMapClassify", @"Assets\Model\Map\minimap_classify.onnx");

    /// <summary>
    /// 小地图位置检测模型，用于在攻略视频的画面中找到小地图（视频跟跑）
    /// </summary>
    public static readonly BgiOnnxModel MiniMapDetect =
        Register("MiniMapDetect", @"Assets\Model\Common\minimap_detect_sim.onnx");

    /// <summary>
    /// Silero 人声检测模型
    /// </summary>
    public static readonly BgiOnnxModel SileroVad =
        Register("SileroVad", @"Assets\Model\Vad\silero_vad.onnx");

    // PaddleOCR V4、V5 及多语言模型已移入插件（bettergi-plugins 仓库），主程序只内置 V6

    /// <summary>
    /// paddleOCR V6 检测模型
    /// </summary>
    public static readonly BgiOnnxModel PaddleOcrDetV6 =
        Register("PpOcrDetV6", @"Assets\Model\PaddleOCR\Det\V6\PP-OCRv6_small_det_infer\slim.onnx");

    /// <summary>
    /// paddleOCR V6 识别模型
    /// </summary>
    public static readonly BgiOnnxModel PaddleOcrRecV6 =
        Register("PpOcrRecV6", @"Assets\Model\PaddleOCR\Rec\V6\PP-OCRv6_small_rec_infer\slim.onnx");

    #endregion

    public BgiOnnxModel(string name, string modelRelativePath)
    {
        Name = name;
        ModelRelativePath = modelRelativePath;
    }

    public static bool IsModelExist(BgiOnnxModel model)
    {
        return File.Exists(model.ModalPath);
    }


    /// <summary>
    /// 获取全部已注册的模型文件
    /// </summary>
    /// <returns></returns>
    public static ImmutableList<BgiOnnxModel> GetAll()
    {
        return RegisteredModels.ToImmutableList();
    }

    private static BgiOnnxModel Register(string name, string modelRelativePath)
    {
        var model = new BgiOnnxModel(name, modelRelativePath);
        RegisteredModels.Add(model);
        return model;
    }
}
