using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Model.GameUI;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.Music.Service;

public sealed class MusicInstrumentSwitcher : IMusicInstrumentSwitcher
{
    private const int InstrumentSwitchCooldownMilliseconds = 5000;
    private const int PerformanceUiOpenRetryCount = 3;
    private const int PerformanceUiOpenWaitMilliseconds = 2000;
    private const int PerformanceUiRetryIntervalMilliseconds = 1000;
    private const int PerformanceUiReadyMilliseconds = 3000;
    private const int SettingsPanelOpenRetryCount = 10;
    private const int SettingsPanelPollMilliseconds = 200;
    private const int CurrentInstrumentOcrRetryCount = 30;
    private const int CurrentInstrumentOcrIntervalMilliseconds = 300;
    private const double PerformanceSettingsThreshold = 0.8;

    private readonly ILogger<MusicInstrumentSwitcher> _logger = App.GetLogger<MusicInstrumentSwitcher>();

    /// <summary>
    /// 游戏运行环境服务。进程级单例不持有运行环境，每次切换乐器时读取 Current
    /// </summary>
    private readonly GameRuntimeService _runtimeService;

    /// <summary>
    /// 由容器创建
    /// </summary>
    /// <param name="runtimeService">游戏运行环境服务</param>
    public MusicInstrumentSwitcher(GameRuntimeService runtimeService)
    {
        _runtimeService = runtimeService;
    }

    public async Task<bool> SwitchToAsync(string instrumentName, CancellationToken cancellationToken)
    {
        instrumentName = NormalizeInstrumentName(instrumentName);
        if (string.IsNullOrWhiteSpace(instrumentName))
        {
            return false;
        }

        // 本次切换只使用开始时的运行环境，中途换绑时后续截图与等待按正常中断处理
        if (_runtimeService.Current is not { } runtime)
        {
            _logger.LogWarning("截图器未启动，无法自动切换乐器：{InstrumentName}", instrumentName);
            return false;
        }

        var keepInstrumentUiOpen = false;
        var uiInteractionStarted = false;
        try
        {
            using var instrumentTemplate = GameTaskManager.LoadAssetImage(
                "Music",
                Path.Combine("Instruments", $"{instrumentName}.png"),
                runtime.SystemInfo);
            using var settingTemplate = GameTaskManager.LoadAssetImage("Music", "setting.png", runtime.SystemInfo);
            using var settingGreyTemplate = new Mat();
            Cv2.CvtColor(settingTemplate, settingGreyTemplate, ColorConversionCodes.BGR2GRAY);
            var performanceSettingsRo = CreatePerformanceSettingsRecognition(runtime, settingTemplate, settingGreyTemplate);
            uiInteractionStarted = true;

            var currentInstrument = await InspectCurrentPerformanceInstrumentAsync(
                runtime,
                instrumentName,
                performanceSettingsRo,
                cancellationToken);
            if (currentInstrument == PerformanceInstrumentCheck.Matches)
            {
                keepInstrumentUiOpen = true;
                return true;
            }

            await new ReturnMainUiTask(runtime).Start(cancellationToken);
            await AutoArtifactSalvageTask.OpenInventory(
                runtime,
                GridScreenName.Gadget,
                InputHub.Foreground,
                _logger,
                cancellationToken);

            var recognitionObject = new RecognitionObject
            {
                Name = instrumentName,
                RecognitionType = RecognitionTypes.TemplateMatch,
                TemplateImageMat = instrumentTemplate,
                Threshold = 0.75,
                Use3Channels = true
            };

            if (!await SelectInstrumentAsync(runtime, recognitionObject, cancellationToken))
            {
                _logger.LogError("未在背包中找到乐器：{InstrumentName}", instrumentName);
                return false;
            }

            var buttonText = await WaitForEquipButtonTextAsync(runtime, cancellationToken);
            var replaceText = GameTextService.Instance.Get(GameTextKeys.Common.Replace);
            var unequipText = GameTextService.Instance.Get(GameTextKeys.Common.Unequip);
            if (buttonText.Contains(replaceText, StringComparison.Ordinal))
            {
                ClickEquipButton(runtime);
                await runtime.Delay(500, cancellationToken);
            }
            else if (!buttonText.Contains(unequipText, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "无法确认乐器 {InstrumentName} 的装备按钮，识别结果：{ButtonText}",
                    instrumentName,
                    buttonText);
                return false;
            }

            await new ReturnMainUiTask(runtime).Start(cancellationToken);
            _logger.LogInformation("乐器已就绪：{InstrumentName}，等待切换完成后打开演奏界面", instrumentName);
            await runtime.Delay(InstrumentSwitchCooldownMilliseconds, cancellationToken);

            if (!await OpenPerformanceUiAsync(runtime, performanceSettingsRo, cancellationToken))
            {
                _logger.LogError("已装备乐器 {InstrumentName}，但未能打开演奏界面", instrumentName);
                return false;
            }

            _logger.LogInformation("乐器已就绪并已进入演奏界面：{InstrumentName}，即将开始演奏", instrumentName);
            keepInstrumentUiOpen = true;
            return true;
        }
        catch (FileNotFoundException)
        {
            _logger.LogWarning("自动换乐器暂不支持该乐器档案：{InstrumentName}", instrumentName);
            return false;
        }
        finally
        {
            if (uiInteractionStarted
                && !keepInstrumentUiOpen
                && !cancellationToken.IsCancellationRequested)
            {
                await new ReturnMainUiTask(runtime).Start(cancellationToken);
            }
        }
    }

    /// <summary>
    /// 已在演奏界面时打开设置面板，确认当前乐器是否就是目标乐器
    /// </summary>
    private async Task<PerformanceInstrumentCheck> InspectCurrentPerformanceInstrumentAsync(
        GameRuntime runtime,
        string instrumentName,
        RecognitionObject performanceSettingsRo,
        CancellationToken cancellationToken)
    {
        if (!IsInPerformanceUi(runtime, performanceSettingsRo))
        {
            return PerformanceInstrumentCheck.NotInPerformanceUi;
        }

        _logger.LogInformation("检测到当前处于演奏界面，正在确认当前乐器...");
        ClickPerformanceSettingsButton(runtime, performanceSettingsRo);
        if (!await WaitForPerformanceSettingsPanelAsync(runtime, performanceSettingsRo, cancellationToken))
        {
            _logger.LogWarning("未检测到演奏设置面板打开，将继续执行乐器切换");
            return PerformanceInstrumentCheck.Unknown;
        }

        var currentInstrument = await ReadCurrentInstrumentNameAsync(runtime, cancellationToken);
        if (string.IsNullOrWhiteSpace(currentInstrument))
        {
            _logger.LogWarning("未识别到当前乐器名称，将继续执行乐器切换");
            return PerformanceInstrumentCheck.Unknown;
        }

        if (MatchesInstrumentName(currentInstrument, instrumentName))
        {
            _logger.LogInformation(
                "当前乐器：{CurrentInstrument}（期望：{TargetInstrument}），无需切换",
                currentInstrument,
                instrumentName);
            InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
            await runtime.Delay(PerformanceUiReadyMilliseconds, cancellationToken);
            return PerformanceInstrumentCheck.Matches;
        }

        _logger.LogInformation(
            "当前乐器：{CurrentInstrument}（期望：{TargetInstrument}），准备切换",
            currentInstrument,
            instrumentName);
        return PerformanceInstrumentCheck.Mismatches;
    }

    /// <summary>
    /// 使用快捷小道具打开演奏界面，未打开时重试
    /// </summary>
    private async Task<bool> OpenPerformanceUiAsync(
        GameRuntime runtime,
        RecognitionObject performanceSettingsRo,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= PerformanceUiOpenRetryCount; attempt++)
        {
            if (attempt > 1 && IsInPerformanceUi(runtime, performanceSettingsRo))
            {
                return true;
            }

            InputHub.Foreground.SimulateAction(GIActions.QuickUseGadget);
            await runtime.Delay(PerformanceUiOpenWaitMilliseconds, cancellationToken);
            if (IsInPerformanceUi(runtime, performanceSettingsRo))
            {
                return true;
            }

            _logger.LogDebug(
                "按下 Z 后尚未检测到演奏界面（第 {Attempt}/{MaxAttempt} 次）",
                attempt,
                PerformanceUiOpenRetryCount);
            if (attempt < PerformanceUiOpenRetryCount)
            {
                await runtime.Delay(PerformanceUiRetryIntervalMilliseconds, cancellationToken);
            }
        }

        return false;
    }

    /// <summary>
    /// 等待演奏设置面板打开（设置按钮被面板遮住）
    /// </summary>
    private async Task<bool> WaitForPerformanceSettingsPanelAsync(
        GameRuntime runtime,
        RecognitionObject performanceSettingsRo,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < SettingsPanelOpenRetryCount; i++)
        {
            await runtime.Delay(SettingsPanelPollMilliseconds, cancellationToken);
            if (!IsInPerformanceUi(runtime, performanceSettingsRo))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 画面上有演奏设置按钮时视为处于演奏界面
    /// </summary>
    private static bool IsInPerformanceUi(GameRuntime runtime, RecognitionObject performanceSettingsRo)
    {
        using var capture = runtime.CaptureToRectArea();
        using var result = capture.Find(performanceSettingsRo);
        return result.IsExist();
    }

    /// <summary>
    /// 点击演奏设置按钮，识别不到时点击它的固定位置
    /// </summary>
    private static void ClickPerformanceSettingsButton(GameRuntime runtime, RecognitionObject performanceSettingsRo)
    {
        using var capture = runtime.CaptureToRectArea();
        using var result = capture.Find(performanceSettingsRo);
        if (result.IsExist())
        {
            result.Click();
            return;
        }

        using var buttonRegion = capture.DeriveCrop(GetPerformanceSettingsButtonRect(runtime));
        buttonRegion.Click();
    }

    /// <summary>
    /// 从演奏设置面板读取当前乐器名称，一直识别不到时返回空字符串
    /// </summary>
    private static async Task<string> ReadCurrentInstrumentNameAsync(GameRuntime runtime, CancellationToken cancellationToken)
    {
        for (var i = 0; i < CurrentInstrumentOcrRetryCount; i++)
        {
            using var capture = runtime.CaptureToRectArea();
            using var region = capture.DeriveCrop(GetCurrentInstrumentNameRect(runtime));
            var text = NormalizeOcrText(OcrFactory.Paddle.Ocr(region.SrcMat));
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            await runtime.Delay(CurrentInstrumentOcrIntervalMilliseconds, cancellationToken);
        }

        return string.Empty;
    }

    /// <summary>
    /// 创建演奏设置按钮的识别对象
    /// </summary>
    private static RecognitionObject CreatePerformanceSettingsRecognition(
        GameRuntime runtime,
        Mat settingTemplate,
        Mat settingGreyTemplate)
    {
        return new RecognitionObject
        {
            Name = "MusicPerformanceSettings",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = settingTemplate,
            TemplateImageGreyMat = settingGreyTemplate,
            RegionOfInterest = GetPerformanceSettingsButtonRect(runtime),
            Threshold = PerformanceSettingsThreshold,
            DrawOnWindow = false
        };
    }

    /// <summary>
    /// 识别到的乐器名称是否包含目标乐器名称
    /// </summary>
    private static bool MatchesInstrumentName(string currentInstrument, string targetInstrument)
    {
        return NormalizeOcrText(currentInstrument)
            .Contains(NormalizeOcrText(targetInstrument), StringComparison.Ordinal);
    }

    /// <summary>
    /// 去掉识别文字中的空白字符
    /// </summary>
    private static string NormalizeOcrText(string? text)
    {
        return string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    }

    /// <summary>
    /// 演奏设置按钮在截图区域中的位置
    /// </summary>
    private static Rect GetPerformanceSettingsButtonRect(GameRuntime runtime)
    {
        var scale = runtime.SystemInfo.AssetScale;
        return new Rect(1578, 10, 80, 80).Multiply(scale);
    }

    /// <summary>
    /// 当前乐器名称在截图区域中的位置
    /// </summary>
    private static Rect GetCurrentInstrumentNameRect(GameRuntime runtime)
    {
        var scale = runtime.SystemInfo.AssetScale;
        return new Rect(1035, 166, 254, 109).Multiply(scale);
    }

    /// <summary>
    /// 在背包小道具页逐格查找并点击目标乐器
    /// </summary>
    /// <param name="runtime">本次切换使用的运行环境</param>
    /// <param name="recognitionObject">乐器图标的识别对象</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task<bool> SelectInstrumentAsync(
        GameRuntime runtime,
        RecognitionObject recognitionObject,
        CancellationToken cancellationToken)
    {
        var gridScreen = new GridScreen(
            runtime,
            GridParams.Templates[GridScreenName.Gadget],
            _logger,
            cancellationToken);
        await foreach (var (page, rect) in gridScreen.WithCancellation(cancellationToken))
        {
            using var itemRegion = page.DeriveCrop(rect);
            using var result = itemRegion.Find(recognitionObject);
            if (!result.IsExist())
            {
                continue;
            }

            itemRegion.Click();
            await runtime.Delay(500, cancellationToken);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 等待装备按钮出现"替换"或"卸下"文字，返回最后一次识别结果
    /// </summary>
    /// <param name="runtime">本次切换使用的运行环境</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task<string> WaitForEquipButtonTextAsync(GameRuntime runtime, CancellationToken cancellationToken)
    {
        var result = string.Empty;
        for (var i = 0; i < 6; i++)
        {
            using var capture = runtime.CaptureToRectArea();
            using var buttonRegion = capture.DeriveCrop(GetEquipButtonRect(runtime));
            result = OcrFactory.Paddle.Ocr(buttonRegion.SrcMat);
            var replaceText = GameTextService.Instance.Get(GameTextKeys.Common.Replace);
            var unequipText = GameTextService.Instance.Get(GameTextKeys.Common.Unequip);
            if (result.Contains(replaceText, StringComparison.Ordinal)
                || result.Contains(unequipText, StringComparison.Ordinal))
            {
                return result;
            }

            await runtime.Delay(300, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// 点击装备按钮
    /// </summary>
    /// <param name="runtime">本次切换使用的运行环境</param>
    private static void ClickEquipButton(GameRuntime runtime)
    {
        using var capture = runtime.CaptureToRectArea();
        using var buttonRegion = capture.DeriveCrop(GetEquipButtonRect(runtime));
        buttonRegion.Click();
    }

    /// <summary>
    /// 装备按钮在截图区域中的位置
    /// </summary>
    /// <param name="runtime">本次切换使用的运行环境</param>
    private static Rect GetEquipButtonRect(GameRuntime runtime)
    {
        var scale = runtime.SystemInfo.AssetScale;
        return new Rect(1600, 965, 260, 90).Multiply(scale);
    }

    private static string NormalizeInstrumentName(string instrumentName)
    {
        return instrumentName
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;
    }

    /// <summary>
    /// 演奏界面中当前乐器的检查结果
    /// </summary>
    private enum PerformanceInstrumentCheck
    {
        NotInPerformanceUi,
        Matches,
        Mismatches,
        Unknown
    }
}
