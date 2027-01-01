using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service;
using Vanara.PInvoke;
using BetterGenshinImpact.GameTask.AutoFishing;
using BetterGenshinImpact.ViewModel.Pages;
using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Threading;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

using BetterGenshinImpact.GameTask.Common.Exceptions;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.Helpers.Extensions;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Script.Dependence;

public class Genshin
{
    private RECT captureAreaRect;
    private readonly ILogger<Genshin> _logger = App.GetLogger<Genshin>();

    /// <summary>
    /// 当前脚本执行的取消令牌。
    /// </summary>
    private readonly CancellationToken _ct;

    /// <summary>
    /// 本次脚本运行使用的运行环境，所有截图与子任务都作用在它上面
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根，创建子任务时传入
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 截图保存服务，只有自动钓鱼开启关键帧截图时需要；未提供时钓鱼任务跳过保存
    /// </summary>
    private readonly GameScreenshotService? _screenshots;

    /// <summary>
    /// 创建原神脚本能力宿主。
    /// </summary>
    /// <param name="runtime">本次脚本运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="ct">当前脚本执行的取消令牌</param>
    /// <param name="screenshots">截图保存服务（进程级，由 InitHost 等创建方传入），可为空</param>
    public Genshin(GameRuntime runtime, AllConfig config, CancellationToken ct, GameScreenshotService? screenshots = null)
    {
        _runtime = runtime;
        _config = config;
        _ct = ct;
        _screenshots = screenshots;
        // 构造期快照：创建宿主时记录本次运行环境的尺寸信息（与原来字段初始化器的取值时机一致）
        captureAreaRect = runtime.SystemInfo.CaptureAreaRect;
        ScaleTo1080PRatio = runtime.SystemInfo.ScaleTo1080PRatio;
        LazyNavigationInstance = new Lazy<NavigationInstance>(() =>
        {
            var matchingMethod = _config.PathingConditionConfig.MapMatchingMethod;
            Navigation.WarmUp(matchingMethod);
            return new NavigationInstance();
        });
    }

    /// <summary>
    /// 游戏宽度
    /// </summary>
    public int Width => captureAreaRect.Width;

    /// <summary>
    /// 游戏高度
    /// </summary>
    public int Height => captureAreaRect.Height;

    /// <summary>
    /// 游戏窗口大小相比1080P的缩放比例
    /// </summary>
    public double ScaleTo1080PRatio { get; }

    /// <summary>
    /// 系统屏幕的DPI缩放比例
    /// </summary>
    public double ScreenDpiScale => _runtime.SystemInfo.DpiScale;
    
    /// <summary>
    /// 通过 OCR 识别当前角色的 UID
    /// </summary>
    /// <returns>UID 数字，如果识别失败则返回 0</returns>
    public Task<int> Uid()
    {
        // 登记本轮 JS 宿主操作；脚本停止后必须等待业务方法真正退出再释放游戏所有权。
        using var scriptOperation = ScriptHostOperations.Enter();
        return Task.FromResult(Bv.Uid(_runtime));
    }
    
    public Lazy<NavigationInstance> LazyNavigationInstance { get; }

    /// <summary>
    /// 传送到指定位置
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <returns></returns>
    public async Task Tp(double x, double y)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct).Tp(x, y);
    }

    public async Task Tp(double x, double y, string mapName, bool force)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct).Tp(x, y, mapName, force);
    }

    public async Task Tp(double x, double y, bool force)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct).Tp(x, y, MapTypes.Teyvat.ToString(), force);
    }

    /// <summary>
    /// 传送到指定位置
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <returns></returns>
    public async Task Tp(string x, string y)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        double.TryParse(x, out var dx);
        double.TryParse(y, out var dy);
        await Tp(dx, dy);
    }

    public async Task Tp(string x, string y, bool force)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        double.TryParse(x, out var dx);
        double.TryParse(y, out var dy);
        await Tp(dx, dy, force);
    }


    #region 大地图操作

    /// <summary>
    /// 移动大地图到指定坐标
    /// </summary>
    /// <remarks>
    /// 与内置传送功能不同，此方法不会多次重试。
    /// 为避免初次中心点识别失败，建议先使用 SetBigMapZoomLevel 设置合适的大地图缩放等级。
    /// </remarks>
    /// <param name="x">目标X坐标</param>
    /// <param name="y">目标Y坐标</param>
    /// <param name="forceCountry">强制指定移动大地图时先切换的国家，默认为null</param>
    public async Task MoveMapTo(double x, double y, string? forceCountry = null)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        await tpTask.CheckInBigMapUi();
        await tpTask.SwitchRecentlyCountryMap(x, y, forceCountry);
        await tpTask.MoveMapTo(x, y, MapTypes.Teyvat.ToString());
    }

    /// <summary>
    /// 点击大地图上的指定坐标。
    /// </summary>
    /// <remarks>
    /// 该方法会先把目标移动到大地图的可点击安全区域，再执行一次点击。
    /// </remarks>
    /// <param name="x">目标X坐标。</param>
    /// <param name="y">目标Y坐标。</param>
    /// <param name="forceCountry">强制指定移动大地图时先切换的国家，默认为null。</param>
    public async Task ClickMapPoint(double x, double y, string? forceCountry = null)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        await tpTask.CheckInBigMapUi();
        await tpTask.SwitchRecentlyCountryMap(x, y, forceCountry);
        await tpTask.ClickMapPoint(x, y, MapTypes.Teyvat.ToString());
    }

    /// <summary>
    /// 移动大地图到指定坐标
    /// </summary>
    /// <remarks>
    /// 与内置传送功能不同，此方法不会多次重试。
    /// 为避免初次中心点识别失败，建议先使用 SetBigMapZoomLevel 设置合适的大地图缩放等级。
    /// </remarks>
    /// <param name="x">目标X坐标</param>
    /// <param name="y">目标Y坐标</param>
    /// <param name="mapName">指定要移动的大地图</param>
    public async Task MoveIndependentMapTo(int x, int y, string mapName, string? forceCountry = null)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        await tpTask.CheckInBigMapUi();
        // 切换地区
        if (mapName == MapTypes.Teyvat.ToString())
        {
            // 计算传送点位置离哪张地图切换后的中心点最近，切换到该地图
            await tpTask.SwitchRecentlyCountryMap(x, y, forceCountry);
        }
        else
        {
            // 直接切换地区
            await tpTask.SwitchArea(MapTypesExtensions.ParseFromName(mapName).GetDescription());
        }
        await tpTask.MoveMapTo(x, y, mapName);
    }

    /// <summary>
    /// 获取当前大地图缩放等级
    /// </summary>
    /// <returns>当前大地图缩放等级，范围1.0-6.0</returns>
    public double GetBigMapZoomLevel()
    {
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        using var capture = _runtime.CaptureToRectArea();
        return tpTask.GetBigMapZoomLevel(capture);
    }

    /// <summary>
    /// 将大地图缩放等级设置为指定值
    /// </summary>
    /// <remarks>
    /// 缩放等级说明：
    /// - 数值范围：1.0(最大地图) 到 6.0(最小地图)
    /// - 缩放效果：数值越大，地图显示范围越广，细节越少
    /// - 缩放位置：1.0 对应缩放条最上方，6.0 对应缩放条最下方
    /// - 推荐范围：建议在 2.0 到 5.0 之间调整，过大或过小可能影响操作
    /// </remarks>
    /// <param name="zoomLevel">目标缩放等级，范围 1.0-6.0</param>
    public async Task SetBigMapZoomLevel(double zoomLevel)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        double currentZoomLevel = GetBigMapZoomLevel();
        await tpTask.AdjustMapZoomLevel(currentZoomLevel, zoomLevel);
    }

    /// <summary>
    /// 传送到用户指定的七天神像
    /// </summary>
    public async Task TpToStatueOfTheSeven()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        await tpTask.TpToStatueOfTheSeven();
    }

    /// <summary>
    /// 获取当前在大地图上的位置坐标
    /// </summary>
    /// <returns>包含X和Y坐标的Point2f结构体</returns>
    public Point2f? GetPositionFromBigMap()
    {
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        return tpTask.GetPositionFromBigMap(MapTypes.Teyvat.ToString());
    }

    /// <summary>
    /// 获取当前在大地图上的位置坐标
    /// </summary>
    /// <param name="mapName">大地图名称</param>
    /// <returns>包含X和Y坐标的Point2f结构体</returns>
    public Point2f? GetPositionFromBigMap(string mapName)
    {
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct);
        return tpTask.GetPositionFromBigMap(mapName);
    }

    /// <summary>
    /// 获取当前在小地图上的位置坐标
    /// </summary>
    /// <returns>包含X和Y坐标的Point2f结构体</returns>
    public Point2f? GetPositionFromMap()
    {
        return GetPositionFromMap(MapTypes.Teyvat.ToString());
    }
    
    public Point2f? GetPositionFromMapWithMatchingMethod(string matchingMethod)
    {
        return GetPositionFromMapWithMatchingMethod(nameof(MapTypes.Teyvat), matchingMethod);
    }

    public float GetCameraOrientation()
    {
        using var imageRegion = _runtime.CaptureToRectArea();
        return CameraOrientation.Compute(imageRegion.SrcMat);
    }

    /// <summary>
    /// 获取当前在小地图上的位置坐标，如果缓存时间内有匹配成功的坐标优先返回缓存坐标，否则调用NavigationInstance的getPositionStable
    /// </summary>
    /// <param name="mapName">大地图名称</param>
    /// <param name="cacheTimeMs">缓存时间，单位毫秒，默认900ms</param>
    /// <returns>包含X和Y坐标的Point2f结构体</returns>
    public Point2f? GetPositionFromMap(string mapName, int cacheTimeMs = 900)
    {
        var matchingMethod = _config.PathingConditionConfig.MapMatchingMethod;
        return GetPositionFromMapWithMatchingMethod(mapName,matchingMethod, cacheTimeMs);
    }
    
    public Point2f? GetPositionFromMapWithMatchingMethod(string mapName, string matchingMethod, int cacheTimeMs = 900)
    {
        using var imageRegion = _runtime.CaptureToRectArea();
        if (!Bv.IsInMainUi(imageRegion))
        {
            throw new InvalidOperationException("不在主界面，无法识别小地图坐标");
        }
        return MapManager.GetMap(mapName, matchingMethod)
            .ConvertImageCoordinatesToGenshinMapCoordinates(LazyNavigationInstance.Value
                .GetPositionStableByCache(imageRegion, mapName, matchingMethod, cacheTimeMs));
    }
    
    /// <summary>
    /// 获取当前在小地图上的位置坐标, 局部匹配, 需要世界坐标, 在坐标附近匹配, 失败不进行全局匹配
    /// </summary>
    /// <param name="mapName">大地图名称</param>
    /// <param name="x">世界坐标x</param>
    /// <param name="y">世界坐标y</param>
    /// <returns>包含X和Y坐标的Point2f结构体</returns>
    public Point2f? GetPositionFromMap(string mapName, float x, float y)
    {
        using var imageRegion = _runtime.CaptureToRectArea();
        if (!Bv.IsInMainUi(imageRegion))
        {
            throw new InvalidOperationException("不在主界面，无法识别小地图坐标");
        }
        var matchingMethod = _config.PathingConditionConfig.MapMatchingMethod;
        var sceneMap = MapManager.GetMap(mapName, matchingMethod);
        var navigationInstance = LazyNavigationInstance.Value;
        var pos = sceneMap.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f(x, y));
        navigationInstance.SetPrevPosition(pos.X, pos.Y);
        return sceneMap.ConvertImageCoordinatesToGenshinMapCoordinates(navigationInstance.GetPosition(imageRegion, mapName, matchingMethod));
    }

    #endregion 大地图操作

    /// <summary>
    /// 切换队伍
    /// </summary>
    /// <param name="partyName">队伍界面自定义的队伍名称</param>
    /// <returns></returns>
    public async Task<bool> SwitchParty(string partyName)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        try
        {
            return await new SwitchPartyTask(_runtime).Start(partyName, _ct);
        }
        catch (PartySetupFailedException)
        {
            return false;//释放失败状态给调用方，否则失败后会退出任务。
        }
    }

    /// <summary>
    /// 按槽位重组当前队伍角色。
    /// </summary>
    /// <param name="slot1">1 号位角色名。</param>
    /// <param name="slot2">2 号位角色名。</param>
    /// <param name="slot3">3 号位角色名。</param>
    /// <param name="slot4">4 号位角色名。</param>
    /// <param name="usePhysicalSlots">是否将 slot1-slot4 解释为队伍物理槽位；false 时按当前玩家可控角色顺序解释。</param>
    /// <returns>完成保存并返回主界面返回 true；参数无效、目标角色未找到或流程失败返回 false。</returns>
    /// <remarks>
    /// 未传入的槽位默认跳过；空字符串表示跳过对应槽位。
    /// 物理槽位调用示例：<c>await genshin.SwitchCharacter("胡桃", "夜兰", "", "钟离");</c>
    /// 可控顺序调用示例：<c>await genshin.SwitchCharacter("胡桃", "夜兰", "", "", false);</c>
    /// 该方法表示重组队伍槽位角色，不是按数字键切换当前出战角色。
    /// </remarks>
    public async Task<bool> SwitchCharacter(
        string slot1 = "",
        string slot2 = "",
        string slot3 = "",
        string slot4 = "",
        bool usePhysicalSlots = true)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        try
        {
            return await new SwitchCharacterStateMachineTask(_runtime, _config).Start(
                slot1,
                slot2,
                slot3,
                slot4,
                usePhysicalSlots,
                _ct);
        }
        catch (PartySetupFailedException ex)
        {
            _logger.LogError(ex, "切换角色失败：{Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 清除当前调度器的队伍缓存
    /// </summary>
    public void ClearPartyCache()
    {
        RunnerContext.Instance.ClearCombatScenes();
    }


    /// <summary>
    /// 自动点击空月祝福
    /// </summary>
    /// <returns></returns>
    public async Task BlessingOfTheWelkinMoon()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new BlessingOfTheWelkinMoonTask(_runtime).Start(_ct);
    }

    /// <summary>
    /// 持续对话并选择目标选项
    /// </summary>
    /// <param name="option">选项文本</param>
    /// <param name="skipTimes">跳过次数</param>
    /// <param name="isOrange">是否为橙色选项</param>
    /// <returns></returns>
    public async Task ChooseTalkOption(string option, int skipTimes = 10, bool isOrange = false)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new ChooseTalkOptionTask(_runtime).SingleSelectText(option, _ct, skipTimes, isOrange);
    }

    /// <summary>
    /// 一键领取纪行奖励
    /// </summary>
    /// <returns></returns>
    public async Task ClaimBattlePassRewards()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new ClaimBattlePassRewardsTask(_runtime, _config).RunAsync(NoParam.Instance, _ct);
    }

    /// <summary>
    /// 领取长效历练点奖励
    /// </summary>
    /// <returns></returns>
    public async Task<bool> ClaimEncounterPointsRewards()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var result = await new ClaimEncounterPointsRewardsTask(_runtime, _config).RunAsync(NoParam.Instance, _ct);
        return result.Kind != SoloTaskResultKind.Failed;
    }

    /// <summary>
    /// 领取邮件奖励，异常直接返回给当前脚本调用者。
    /// </summary>
    /// <returns>脚本对象：claimed 表示是否领取到附件，rewards 是物品名称到数量的对象</returns>
    public async Task<object> ClaimMailRewards()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var result = await new ClaimMailRewardsTask(_runtime).RunAsync(NoParam.Instance, _ct);

        // 使用 ExpandoObject，JS 可以直接按属性名访问
        IDictionary<string, object?> rewards = new ExpandoObject();
        foreach (var (name, count) in result.Data?.Rewards.ToDictionary() ?? [])
        {
            rewards[name] = count;
        }

        IDictionary<string, object?> scriptResult = new ExpandoObject();
        scriptResult["claimed"] = result.Data?.Claimed ?? false;
        scriptResult["rewards"] = rewards;
        return scriptResult;
    }

    /// <summary>
    /// 领取尘歌壶奖励，异常直接返回给当前脚本调用者。
    /// </summary>
    public async Task<bool> ClaimSereniteaPotRewards()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        // 进壶方式与购买清单沿用原逻辑：读取当前选中的一条龙配置
        var result = await new GoToSereniteaPotTask(_runtime, _config)
            .RunAsync(SereniteaPotParam.FromSelectedOneDragonConfig(_config), _ct);
        return result.Kind != SoloTaskResultKind.Failed;
    }

    /// <summary>
    /// 前往冒险家协会领取奖励
    /// </summary>
    /// <param name="country">国家名称</param>
    /// <returns></returns>
    public async Task GoToAdventurersGuild(string country)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new GoToAdventurersGuildTask(_runtime, _config).Start(country, _ct);
    }

    /// <summary>
    /// 前往合成台
    /// </summary>
    /// <param name="country">国家名称</param>
    /// <returns></returns>
    public async Task GoToCraftingBench(string country)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new GoToCraftingBenchTask(_runtime, _config).GoToCraftingBench(country, _ct);
    }

    /// <summary>
    /// 前往合成台合成浓缩树脂
    /// </summary>
    /// <param name="country">国家名称</param>
    /// <returns></returns>
    public async Task GoCraftResin(string country)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        // 保留树脂数沿用原逻辑：读取当前选中的一条龙配置；失败时保持原来抛异常的行为
        var result = await new GoToCraftingBenchTask(_runtime, _config)
            .RunAsync(CraftCondensedResinParam.FromSelectedOneDragonConfig(_config, country), _ct);
        if (result.Kind == SoloTaskResultKind.Failed)
        {
            throw new InvalidOperationException(result.Message);
        }
    }

    /// <summary>
    /// 在当前已打开的合成界面中合成指定材料。
    /// </summary>
    /// <param name="materialName">目标成品材料名。</param>
    /// <param name="quantity">目标合成个数，必须大于 0。</param>
    /// <param name="materialType">材料筛选类型；为空时从物品模型 CSV 中读取。</param>
    /// <param name="bonusType">合成加成角色类型，可为“概率返还素材”或“概率额外产出”；为空时不切换加成。</param>
    /// <returns>合成执行结果。</returns>
    public async Task<CraftMaterialResult> CraftMaterial(string materialName, int quantity, string? materialType = null, string? bonusType = null)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        return await new CraftMaterialTask(_runtime, materialName, quantity, materialType, bonusType).Start(_ct);
    }

    /// <summary>
    /// 返回主界面
    /// </summary>
    /// <returns></returns>
    public async Task ReturnMainUi()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new ReturnMainUiTask(_runtime).Start(_ct);
    }

    /// <summary>
    /// 钓鱼
    /// </summary>
    /// <returns></returns>
    public async Task AutoFishing(int fishingTimePolicy = 0)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        var taskSettingsPageViewModel = App.GetService<TaskSettingsPageViewModel>();
        if (taskSettingsPageViewModel == null)
        {
            throw new ArgumentNullException(nameof(taskSettingsPageViewModel), "内部视图模型对象为空");
        }

        var param = AutoFishingTaskParam.BuildFromConfig(_config.AutoFishingConfig, taskSettingsPageViewModel.SaveScreenshotOnKeyTick);
        param.FishingTimePolicy = (FishingTimePolicy)fishingTimePolicy;
        await new AutoFishingTask(_runtime, _config, _screenshots).RunAsync(param, _ct);
    }

    /// <summary>
    /// 重新登录原神
    /// </summary>
    /// <returns></returns>
    public async Task Relogin()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new ExitAndReloginJob(_runtime).Start(_ct);
    }
    
    /// <summary>
    /// 进出千星奇域
    /// </summary>
    /// <returns></returns>
    public async Task WonderlandCycle()
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        await new EnterAndExitWonderlandJob(_runtime).Start(_ct);
    }

    /// <summary>
    /// 调整时间
    /// </summary>
    /// <param name="hour">目标小时(0-24)</param>
    /// <param name="minute">目标分钟(0-59)</param>
    /// <param name="skip">是否跳过动画（默认为否）</param>
    /// <returns></returns>
    public async Task SetTime(int hour, int minute, bool skip = false)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        if ( hour < 0 || hour > 24)
            throw new ArgumentException($"无效的小时值: {hour}，必须是 0-24 之间的整数字符", nameof(hour));
        if (minute < 0 || minute > 59)
            throw new ArgumentException($"无效的分钟值: {minute}，必须是 0-59 之间的整数字符", nameof(minute));
        await new SetTimeTask(_runtime).Start(hour, minute, _ct, skip);
    }
    
    /// <summary>
    /// 调整时间
    /// </summary>
    /// <param name="hour">目标小时(0-24的字符类型)</param>
    /// <param name="minute">目标分钟(0-59的字符类型)</param>
    /// <param name="skip">是否跳过动画（默认为否）</param>
    /// <returns></returns>
    public async Task SetTime(string hour, string minute, bool skip = false)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        if (!int.TryParse(hour, out var h) || h < 0 || h > 24)
            throw new ArgumentException($"无效的小时值: {hour}，必须是 0-24 之间的整数字符", nameof(hour));
        if (!int.TryParse(minute, out var m) || m < 0 || m > 59)
            throw new ArgumentException($"无效的分钟值: {minute}，必须是 0-59 之间的整数字符", nameof(minute));
        await new SetTimeTask(_runtime).Start(h, m, _ct, skip);
    }

    // /// <summary>
    // /// 莉奈娅挖矿，调试使用，暂时注释
    // /// </summary>
    // /// <param name="mineCount">射箭次数，默认1</param>
    // /// <param name="scanRounds">大循环寻矿次数。不传则默认5；传单个数字时与射箭次数相同</param>
    // public async Task StartMining(int? mineCount = null, int? scanRounds = null)
    // {
    //     var actualMine = mineCount ?? 1;
    //     var actualScan = scanRounds ?? (mineCount ?? 5);
    //     if (actualScan < actualMine) actualScan = actualMine;
    //     await new LinneaMiningTask(actualScan, actualMine).Start(_ct);
    // }
}
