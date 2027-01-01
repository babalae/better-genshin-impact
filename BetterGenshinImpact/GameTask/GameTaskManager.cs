using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.AutoFight.Assets;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Assets;
using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.GameLoading;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.GameTask.Placeholder;
using BetterGenshinImpact.GameTask.QuickTeleport.Assets;
using OpenCvSharp;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.MapMask.Track;
using BetterGenshinImpact.GameTask.SkillCd;
using BetterGenshinImpact.GameTask.Runtime;
using System;

namespace BetterGenshinImpact.GameTask;

internal class GameTaskManager
{
    /// <summary>
    /// 创建一次截图会话用的全部触发器，按优先级从高到低排列。由 TaskTriggerDispatcher.Start 调用
    /// </summary>
    /// <param name="runtime">本次截图会话绑定的运行环境，触发器在整个会话内只使用它</param>
    /// <param name="config">配置根</param>
    /// <param name="mapTrackRecorder">移动轨迹记录，由地图遮罩触发器使用</param>
    /// <param name="mapPickups">神瞳与宝箱的拾取记录，由地图遮罩触发器使用</param>
    public static List<ITaskTrigger> CreateTriggers(GameRuntime runtime, AllConfig config, MapTrackRecorder mapTrackRecorder, MapPickupService mapPickups)
    {
        List<ITaskTrigger> triggers =
        [
            new TestTrigger(runtime),
            new GameLoadingTrigger(runtime, config),
            new AutoPick.AutoPickTrigger(runtime, config),
            new QuickTeleport.QuickTeleportTrigger(runtime, config),
            new AutoSkip.AutoSkipTrigger(runtime, config),
            new AutoFishing.AutoFishingTrigger(runtime, config),
            new AutoEat.AutoEatTrigger(runtime, config),
            new MapMaskTrigger(runtime, config, mapTrackRecorder, mapPickups),
            new SkillCdTrigger(runtime, config),
        ];

        return [.. triggers.OrderByDescending(t => t.Priority)];
    }

    /// <summary>
    /// 获取素材图片并缩放
    /// </summary>
    /// <returns></returns>
    /// <exception cref="FileNotFoundException"></exception>
    public static Mat LoadAssetImage(string featName, string assertName, ISystemInfo systemInfo, ImreadModes flags = ImreadModes.Color)
    {
        var assetsFolder = Global.Absolute($@"GameTask\{featName}\Assets\{systemInfo.GameScreenSize.Width}x{systemInfo.GameScreenSize.Height}");
        if (!Directory.Exists(assetsFolder))
        {
            assetsFolder = Global.Absolute($@"GameTask\{featName}\Assets\1920x1080");
        }

        if (!Directory.Exists(assetsFolder))
        {
            throw new FileNotFoundException($"未找到{featName}的素材文件夹");
        }

        var filePath = Path.Combine(assetsFolder, assertName);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"未找到{featName}中的{assertName}文件");
        }

        var mat = Mat.FromStream(File.OpenRead(filePath), flags);
        if (systemInfo.GameScreenSize.Width != 1920)
        {
            mat = ResizeHelper.Resize(mat, systemInfo.AssetScale);
        }

        return mat;
    }

    /// <summary>
    /// 根据捕获区域宽高加载素材图片并缩放
    /// </summary>
    /// <returns></returns>
    /// <exception cref="FileNotFoundException"></exception>
    public static Mat LoadAssetImage(string featName, string assertName, int captureWidth, int captureHeight, ImreadModes flags = ImreadModes.Color)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(captureWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(captureHeight);

        var assetsFolder = Global.Absolute($@"GameTask\{featName}\Assets\{captureWidth}x{captureHeight}");
        if (!Directory.Exists(assetsFolder))
        {
            assetsFolder = Global.Absolute($@"GameTask\{featName}\Assets\1920x1080");
        }

        if (!Directory.Exists(assetsFolder))
        {
            throw new FileNotFoundException($"未找到{featName}的素材文件夹");
        }

        var filePath = Path.Combine(assetsFolder, assertName);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"未找到{featName}中的{assertName}文件");
        }

        using var stream = File.OpenRead(filePath);
        var mat = Mat.FromStream(stream, flags);
        if (captureWidth < 1920)
        {
            using (mat)
            {
                return ResizeHelper.Resize(mat, captureWidth / 1920d);
            }
        }

        return mat;
    }
}
