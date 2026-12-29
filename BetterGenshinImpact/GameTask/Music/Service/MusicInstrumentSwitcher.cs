using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Model.GameUI;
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

    public async Task<bool> SwitchToAsync(string instrumentName, CancellationToken cancellationToken)
    {
        instrumentName = NormalizeInstrumentName(instrumentName);
        if (string.IsNullOrWhiteSpace(instrumentName))
        {
            return false;
        }

        var keepInstrumentUiOpen = false;
        var uiInteractionStarted = false;
        try
        {
            using var instrumentTemplate = GameTaskManager.LoadAssetImage(
                "Music",
                Path.Combine("Instruments", $"{instrumentName}.png"));
            using var settingTemplate = GameTaskManager.LoadAssetImage("Music", "setting.png");
            using var settingGreyTemplate = new Mat();
            Cv2.CvtColor(settingTemplate, settingGreyTemplate, ColorConversionCodes.BGR2GRAY);
            var performanceSettingsRo = CreatePerformanceSettingsRecognition(settingTemplate, settingGreyTemplate);
            uiInteractionStarted = true;

            var currentInstrument = await InspectCurrentPerformanceInstrumentAsync(
                instrumentName,
                performanceSettingsRo,
                cancellationToken);
            if (currentInstrument == PerformanceInstrumentCheck.Matches)
            {
                keepInstrumentUiOpen = true;
                return true;
            }

            await new ReturnMainUiTask().Start(cancellationToken);
            await AutoArtifactSalvageTask.OpenInventory(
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

            if (!await SelectInstrumentAsync(recognitionObject, cancellationToken))
            {
                _logger.LogError("未在背包中找到乐器：{InstrumentName}", instrumentName);
                return false;
            }

            var buttonText = await WaitForEquipButtonTextAsync(cancellationToken);
            if (buttonText.Contains("替换", StringComparison.Ordinal))
            {
                ClickEquipButton();
                await Delay(500, cancellationToken);
            }
            else if (!buttonText.Contains("卸下", StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "无法确认乐器 {InstrumentName} 的装备按钮，识别结果：{ButtonText}",
                    instrumentName,
                    buttonText);
                return false;
            }

            await new ReturnMainUiTask().Start(cancellationToken);
            _logger.LogInformation("乐器已就绪：{InstrumentName}，等待切换完成后打开演奏界面", instrumentName);
            await Delay(InstrumentSwitchCooldownMilliseconds, cancellationToken);

            if (!await OpenPerformanceUiAsync(performanceSettingsRo, cancellationToken))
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
                await new ReturnMainUiTask().Start(cancellationToken);
            }
        }
    }

    private async Task<PerformanceInstrumentCheck> InspectCurrentPerformanceInstrumentAsync(
        string instrumentName,
        RecognitionObject performanceSettingsRo,
        CancellationToken cancellationToken)
    {
        if (!IsInPerformanceUi(performanceSettingsRo))
        {
            return PerformanceInstrumentCheck.NotInPerformanceUi;
        }

        _logger.LogInformation("检测到当前处于演奏界面，正在确认当前乐器...");
        ClickPerformanceSettingsButton(performanceSettingsRo);
        if (!await WaitForPerformanceSettingsPanelAsync(performanceSettingsRo, cancellationToken))
        {
            _logger.LogWarning("未检测到演奏设置面板打开，将继续执行乐器切换");
            return PerformanceInstrumentCheck.Unknown;
        }

        var currentInstrument = await ReadCurrentInstrumentNameAsync(cancellationToken);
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
            await Delay(PerformanceUiReadyMilliseconds, cancellationToken);
            return PerformanceInstrumentCheck.Matches;
        }

        _logger.LogInformation(
            "当前乐器：{CurrentInstrument}（期望：{TargetInstrument}），准备切换",
            currentInstrument,
            instrumentName);
        return PerformanceInstrumentCheck.Mismatches;
    }

    private async Task<bool> OpenPerformanceUiAsync(
        RecognitionObject performanceSettingsRo,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= PerformanceUiOpenRetryCount; attempt++)
        {
            if (attempt > 1 && IsInPerformanceUi(performanceSettingsRo))
            {
                return true;
            }

            InputHub.Foreground.SimulateAction(GIActions.QuickUseGadget);
            await Delay(PerformanceUiOpenWaitMilliseconds, cancellationToken);
            if (IsInPerformanceUi(performanceSettingsRo))
            {
                return true;
            }

            _logger.LogDebug(
                "按下 Z 后尚未检测到演奏界面（第 {Attempt}/{MaxAttempt} 次）",
                attempt,
                PerformanceUiOpenRetryCount);
            if (attempt < PerformanceUiOpenRetryCount)
            {
                await Delay(PerformanceUiRetryIntervalMilliseconds, cancellationToken);
            }
        }

        return false;
    }

    private async Task<bool> WaitForPerformanceSettingsPanelAsync(
        RecognitionObject performanceSettingsRo,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < SettingsPanelOpenRetryCount; i++)
        {
            await Delay(SettingsPanelPollMilliseconds, cancellationToken);
            if (!IsInPerformanceUi(performanceSettingsRo))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInPerformanceUi(RecognitionObject performanceSettingsRo)
    {
        using var capture = CaptureToRectArea(forceNew: true);
        using var result = capture.Find(performanceSettingsRo);
        return result.IsExist();
    }

    private static void ClickPerformanceSettingsButton(RecognitionObject performanceSettingsRo)
    {
        using var capture = CaptureToRectArea(forceNew: true);
        using var result = capture.Find(performanceSettingsRo);
        if (result.IsExist())
        {
            result.Click();
            return;
        }

        using var buttonRegion = capture.DeriveCrop(GetPerformanceSettingsButtonRect());
        buttonRegion.Click();
    }

    private static async Task<string> ReadCurrentInstrumentNameAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < CurrentInstrumentOcrRetryCount; i++)
        {
            using var capture = CaptureToRectArea(forceNew: true);
            using var region = capture.DeriveCrop(GetCurrentInstrumentNameRect());
            var text = NormalizeOcrText(OcrFactory.Paddle.Ocr(region.SrcMat));
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            await Delay(CurrentInstrumentOcrIntervalMilliseconds, cancellationToken);
        }

        return string.Empty;
    }

    private static RecognitionObject CreatePerformanceSettingsRecognition(
        Mat settingTemplate,
        Mat settingGreyTemplate)
    {
        return new RecognitionObject
        {
            Name = "MusicPerformanceSettings",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = settingTemplate,
            TemplateImageGreyMat = settingGreyTemplate,
            RegionOfInterest = GetPerformanceSettingsButtonRect(),
            Threshold = PerformanceSettingsThreshold,
            DrawOnWindow = false
        };
    }

    private static bool MatchesInstrumentName(string currentInstrument, string targetInstrument)
    {
        return NormalizeOcrText(currentInstrument)
            .Contains(NormalizeOcrText(targetInstrument), StringComparison.Ordinal);
    }

    private static string NormalizeOcrText(string? text)
    {
        return string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    }

    private static Rect GetPerformanceSettingsButtonRect()
    {
        var scale = TaskContext.Instance().SystemInfo.AssetScale;
        return new Rect(1578, 10, 80, 80).Multiply(scale);
    }

    private static Rect GetCurrentInstrumentNameRect()
    {
        var scale = TaskContext.Instance().SystemInfo.AssetScale;
        return new Rect(1035, 166, 254, 109).Multiply(scale);
    }

    private async Task<bool> SelectInstrumentAsync(
        RecognitionObject recognitionObject,
        CancellationToken cancellationToken)
    {
        var gridScreen = new GridScreen(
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
            await Delay(500, cancellationToken);
            return true;
        }

        return false;
    }

    private static async Task<string> WaitForEquipButtonTextAsync(CancellationToken cancellationToken)
    {
        var result = string.Empty;
        for (var i = 0; i < 6; i++)
        {
            using var capture = CaptureToRectArea(forceNew: true);
            using var buttonRegion = capture.DeriveCrop(GetEquipButtonRect());
            result = OcrFactory.Paddle.Ocr(buttonRegion.SrcMat);
            if (result.Contains("替换", StringComparison.Ordinal)
                || result.Contains("卸下", StringComparison.Ordinal))
            {
                return result;
            }

            await Delay(300, cancellationToken);
        }

        return result;
    }

    private static void ClickEquipButton()
    {
        using var capture = CaptureToRectArea(forceNew: true);
        using var buttonRegion = capture.DeriveCrop(GetEquipButtonRect());
        buttonRegion.Click();
    }

    private static Rect GetEquipButtonRect()
    {
        var scale = TaskContext.Instance().SystemInfo.AssetScale;
        return new Rect(1600, 965, 260, 90).Multiply(scale);
    }

    private static string NormalizeInstrumentName(string instrumentName)
    {
        return instrumentName
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;
    }

    private enum PerformanceInstrumentCheck
    {
        NotInPerformanceUi,
        Matches,
        Mismatches,
        Unknown
    }
}
