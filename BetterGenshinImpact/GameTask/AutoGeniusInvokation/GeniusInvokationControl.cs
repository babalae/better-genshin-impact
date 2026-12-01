using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Assets;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using Point = OpenCvSharp.Point;

namespace BetterGenshinImpact.GameTask.AutoGeniusInvokation;

/// <summary>
/// 用于操控游戏。
/// 每次运行自动七圣召唤时由 <see cref="AutoGeniusInvokationTask"/> 创建，只操作创建时传入的运行环境；
/// 素材按画面尺寸缓存在 <see cref="AutoGeniusInvokationAssets"/> 中，不随实例缓存
/// </summary>
public class GeniusInvokationControl
{
    private readonly ILogger<GeniusInvokationControl> _logger = App.GetLogger<GeniusInvokationControl>();

    /// <summary>
    /// 本次运行使用的运行环境：截图、焦点检查、捕获区域坐标都只使用它
    /// </summary>
    private readonly GameRuntime _runtime;

    private AutoGeniusInvokationConfig _config;

    /// <summary>
    /// 为一次自动七圣召唤创建游戏操控对象
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    public GeniusInvokationControl(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        var captureRect = runtime.SystemInfo.ScaleMax1080PCaptureRect;
        _assets = AutoGeniusInvokationAssets.Get(captureRect.Width, captureRect.Height);
        _actionPhaseDiceMats = _assets.ActionPhaseDiceMats;
        _config = config.AutoGeniusInvokationConfig;
    }

    public static bool OutputImageWhenError = true;

    private CancellationToken _ct;

    private readonly AutoGeniusInvokationAssets _assets;
    private IReadOnlyDictionary<string, Mat> _actionPhaseDiceMats;

    // private IGameCapture? _gameCapture;

    public void Init(CancellationToken ct)
    {
        _ct = ct;
        // _gameCapture = taskParam.Dispatcher.GameCapture;
    }

    public void Sleep(int millisecondsTimeout)
    {
        CheckTask();
        Thread.Sleep(millisecondsTimeout);
        var sleepDelay = _config.SleepDelay;
        if (sleepDelay > 0)
        {
            Thread.Sleep(sleepDelay);
        }
    }

    public Mat CaptureGameMat()
    {
        using var capture = _runtime.CaptureToRectArea();
        return capture.SrcMat.Clone();
    }

    public Mat CaptureGameGreyMat()
    {
        using var capture = _runtime.CaptureToRectArea();
        return capture.CacheGreyMat.Clone();
    }

    public ImageRegion CaptureGameRectArea()
    {
        return _runtime.CaptureToRectArea();
    }

    private RecognitionObject GetRecognitionObject(string objectName)
    {
        return RecognitionAssets.Get("AutoGeniusInvokation", objectName, _runtime.SystemInfo);
    }

    private static RecognitionObject GetRecognitionObject(string objectName, Region region)
    {
        return RecognitionAssets.Get("AutoGeniusInvokation", objectName, region);
    }

    public void CheckTask()
    {
        NewRetry.Do(() =>
        {
            if (_ct is { IsCancellationRequested: true })
            {
                return;
            }

            _runtime.TrySuspend();
            if (!_runtime.IsOperable())
            {
                var name = SystemControl.GetActiveByProcess();
                _logger.LogWarning($"当前获取焦点的窗口为: {name}，不是原神，暂停");
                throw new RetryException("当前获取焦点的窗口不是原神");
            }
        }, TimeSpan.FromSeconds(1), 100);

        if (_ct is { IsCancellationRequested: true })
        {
            throw new TaskCanceledException("任务取消");
        }
    }

    public void CommonDuelPrepare()
    {
        // 1. 选择初始手牌
        Sleep(1000);
        _logger.LogInformation("开始选择初始手牌");
        while (!ClickConfirm())
        {
            // 循环等待选择卡牌画面
            Sleep(1000);
        }

        _logger.LogInformation("点击确认");

        // 2. 选择出战角色
        // 此处选择第2个角色 雷神
        _logger.LogInformation("等待3s对局准备...");
        Sleep(3000);

        // 是否是再角色出战选择界面
        NewRetry.Do(IsInCharacterPickRetryThrowable, TimeSpan.FromSeconds(0.8), 20);
        _logger.LogInformation("识别到已经在角色出战界面，等待1.5s");
        Sleep(1500);
    }

    public void SortActionPhaseDiceMats(HashSet<ElementalType> elementSet)
    {
        _actionPhaseDiceMats = _actionPhaseDiceMats.OrderByDescending(kvp =>
            {
                for (var i = 0; i < elementSet.Count; i++)
                {
                    if (kvp.Key == elementSet.ElementAt(i).ToLowerString())
                    {
                        return i;
                    }
                }

                return -1;
            })
            .ToDictionary(x => x.Key, x => x.Value);
        // 打印排序后的顺序
        var msg = _actionPhaseDiceMats.Aggregate("",
            (current, kvp) => current + $"{kvp.Key.ToElementalType().ToChinese()}| ");
        _logger.LogDebug("当前骰子排序：{Msg}", msg);
    }

    /// <summary>
    /// 获取我方三个角色卡牌区域
    /// </summary>
    /// <returns></returns>
    public List<Rect> GetCharacterRects()
    {
        using var srcMat = CaptureGameMat();
        // 标准开局使用静止卡位。三处血量徽标均可见后才采用预设位置。
        if (srcMat.Width == 1920 && srcMat.Height == 1080 && _config.DefaultCharacterCardRects.Count == 3)
        {
            using var grey = new Mat();
            Cv2.CvtColor(srcMat, grey, ColorConversionCodes.BGR2GRAY);
            var crest = RecognitionAssets.Get("AutoGeniusInvokation", "CharacterHpUpper", grey.Width, grey.Height);
            if (_config.DefaultCharacterCardRects.All(card => HasHpCrest(grey, crest.TemplateImageGreyMat!, card, 0.48)))
            {
                return [.. _config.DefaultCharacterCardRects];
            }
        }

        var halfHeight = srcMat.Height / 2;
        using var bottomMat = new Mat(srcMat, new Rect(0, halfHeight, srcMat.Width, srcMat.Height - halfHeight));

        var lowPurple = new Scalar(235, 245, 198);
        var highPurple = new Scalar(255, 255, 236);
        using var gray = OpenCvCommonHelper.Threshold(bottomMat, lowPurple, highPurple);

        // 水平投影到y轴 正常只有一个连续区域
        var h = ArithmeticHelper.HorizontalProjection(gray);

        // y轴 从上到下确认连续区域
        int y1 = 0, y2 = 0;
        int start = 0;
        var inLine = false;
        for (int i = 0; i < h.Length; i++)
        {
            // 直方图
            if (OutputImageWhenError)
            {
                Cv2.Line(bottomMat, 0, i, h[i], i, Scalar.Yellow);
            }

            if (h[i] > h.Average() * 10)
            {
                if (!inLine)
                {
                    //由空白进入字符区域了，记录标记
                    inLine = true;
                    start = i;
                }
            }
            else if (inLine)
            {
                //由连续区域进入空白区域了
                inLine = false;

                if (y1 == 0)
                {
                    y1 = start;
                    if (OutputImageWhenError)
                    {
                        Cv2.Line(bottomMat, 0, y1, bottomMat.Width, y1, Scalar.Red);
                    }
                }
                else if (y2 == 0 && i - y1 > 20)
                {
                    y2 = i;
                    if (OutputImageWhenError)
                    {
                        Cv2.Line(bottomMat, 0, y2, bottomMat.Width, y2, Scalar.Red);
                    }

                    break;
                }
            }
        }

        if (y1 == 0 || y2 == 0)
        {
            _logger.LogWarning("未识别到角色卡牌区域（Y轴）");
            if (OutputImageWhenError)
            {
                Cv2.ImWrite("log\\character_card_error.jpg", bottomMat);
            }

            throw new RetryException("未获取到角色区域");
        }

        //if (y1 < windowRect.Height / 2 || y2 < windowRect.Height / 2)
        //{
        //    MyLogger.Warn("识别的角色卡牌区域（Y轴）错误：y1:{} y2:{}", y1, y2);
        //    if (OutputImageWhenError)
        //    {
        //        Cv2.ImWrite("log\\character_card_error.jpg", bottomMat);
        //    }

        //    throw new RetryException("未获取到角色区域");
        //}

        // 垂直投影
        var v = ArithmeticHelper.VerticalProjection(gray);

        inLine = false;
        start = 0;
        var colLines = new List<int>();
        //开始根据投影值识别分割点
        for (int i = 0; i < v.Length; ++i)
        {
            if (OutputImageWhenError)
            {
                Cv2.Line(bottomMat, i, 0, i, v[i], Scalar.Yellow);
            }

            if (v[i] > h.Average() * 5)
            {
                if (!inLine)
                {
                    //由空白进入字符区域了，记录标记
                    inLine = true;
                    start = i;
                }
            }
            else if (i - start > 30 && inLine)
            {
                //由连续区域进入空白区域了
                inLine = false;
                if (OutputImageWhenError)
                {
                    Cv2.Line(bottomMat, start, 0, start, bottomMat.Height, Scalar.Red);
                }

                colLines.Add(start);
            }
        }

        if (colLines.Count != 6)
        {
            _logger.LogWarning("未识别到角色卡牌区域（X轴识别点{Count}个）", colLines.Count);
            if (OutputImageWhenError)
            {
                Cv2.ImWrite("log\\character_card_error.jpg", bottomMat);
            }

            throw new RetryException("未获取到角色区域");
        }

        var rects = new List<Rect>();
        for (var i = 0; i < colLines.Count - 1; i++)
        {
            if (i % 2 == 0)
            {
                var r = new Rect(colLines[i], halfHeight + y1, colLines[i + 1] - colLines[i],
                    y2 - y1);
                rects.Add(r);
            }
        }

        if (rects == null || rects.Count != 3)
        {
            throw new RetryException("未获取到角色区域");
        }

        //_logger.LogInformation("识别到角色卡牌区域:{Rects}", rects);

        //Cv2.ImWrite("log\\character_card_success.jpg", bottomMat);
        return rects;
    }

    /// <summary>
    /// 点击捕获区域的相对位置
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <returns></returns>
    public void ClickCaptureArea(int x, int y)
    {
        var rect = _runtime.SystemInfo.CaptureAreaRect;
        ClickExtension.Click(rect.X + x, rect.Y + y);
    }

    /// <summary>
    ///  点击游戏屏幕中心点
    /// </summary>
    public void ClickGameWindowCenter()
    {
        var p = _runtime.SystemInfo.CaptureAreaRect.GetCenterPoint();
        p.Click();
    }

    /*public static Dictionary<string, List<Point>> FindMultiPicFromOneImage(Mat srcMat, Dictionary<string, Mat> imgSubDictionary, double threshold = 0.8)
    {
        var dictionary = new Dictionary<string, List<Point>>();
        foreach (var kvp in imgSubDictionary)
        {
            var list = MatchTemplateHelper.MatchTemplateMulti(srcMat, kvp.Value, threshold);
            dictionary.Add(kvp.Key, list);
            // 把结果给遮掩掉，避免重复识别
            foreach (var point in list)
            {
                Cv2.Rectangle(srcMat, point, new Point(point.X + kvp.Value.Width, point.Y + kvp.Value.Height), Scalar.Black, -1);
            }
        }

        return dictionary;
    }*/

    public static Dictionary<string, List<Point>> FindMultiPicFromOneImage2OneByOne(Mat srcMat,
        IReadOnlyDictionary<string, Mat> imgSubDictionary, double threshold = 0.8)
    {
        var allMatches = new List<TemplateDetection>();
        foreach (var kvp in imgSubDictionary)
        {
            // 先保留每个模板命中的原始候选及分数，后续统一做跨模板去重。
            var matches = MatchTemplateHelper.FindMatches(
                srcMat,
                kvp.Value,
                TemplateMatchModes.CCoeffNormed,
                null,
                threshold,
                -1);

            foreach (var match in matches)
            {
                allMatches.Add(new TemplateDetection(
                    kvp.Key,
                    new Rect(match.Location.X, match.Location.Y, kvp.Value.Width, kvp.Value.Height),
                    match.Score));
            }
        }

        var selectedMatches = new List<TemplateDetection>();
        // 按分数从高到低保留候选，重叠区域默认取分数最高的那个结果。
        foreach (var candidate in allMatches.OrderByDescending(x => x.Score))
        {
            if (selectedMatches.Any(x => CalculateIou(x.Bounds, candidate.Bounds) >= 0.5))
            {
                continue;
            }

            selectedMatches.Add(candidate);
        }

        var dictionary = new Dictionary<string, List<Point>>();
        foreach (var key in imgSubDictionary.Keys)
        {
            dictionary.Add(key, []);
        }

        // 去重后的候选再按元素类型回填成原调用方需要的返回结构。
        foreach (var match in selectedMatches)
        {
            dictionary[match.Element].Add(match.Bounds.Location);
        }

        return dictionary;
    }

    private static double CalculateIou(Rect first, Rect second)
    {
        var intersection = first.Intersect(second);
        if (intersection.Width <= 0 || intersection.Height <= 0)
        {
            return 0;
        }

        var intersectionArea = (double)intersection.Width * intersection.Height;
        return intersectionArea / (first.Width * first.Height + second.Width * second.Height - intersectionArea);
    }

    private readonly record struct TemplateDetection(string Element, Rect Bounds, double Score);

    /// <summary>
    /// 重投骰子
    /// </summary>
    /// <param name="holdElementalTypes">保留的元素类型</param>
    public bool RollPhaseReRoll(params ElementalType[] holdElementalTypes)
    {
        using var gameSnapshot = CaptureGameMat();
        Cv2.CvtColor(gameSnapshot, gameSnapshot, ColorConversionCodes.BGRA2BGR);
        var dictionary = FindMultiPicFromOneImage2OneByOne(gameSnapshot, _assets.RollPhaseDiceMats, 0.73);

        var count = dictionary.Sum(kvp => kvp.Value.Count);

        if (count != 8)
        {
            _logger.LogDebug("投骰子界面识别到了{Count}个骰子,等待重试", count);
            return false;
        }
        else
        {
            _logger.LogInformation("投骰子界面识别到了{Count}个骰子", count);
        }

        int upper = 0, lower = 0;
        foreach (var kvp in dictionary)
        {
            foreach (var point in kvp.Value)
            {
                if (point.Y < gameSnapshot.Height / 2)
                {
                    upper++;
                }
                else
                {
                    lower++;
                }
            }
        }

        if (upper != 4 || lower != 4)
        {
            _logger.LogInformation("骰子识别位置错误,重试");
            return false;
        }

        foreach (var kvp in dictionary)
        {
            // 跳过保留的元素类型
            if (holdElementalTypes.Contains(kvp.Key.ToElementalType()))
            {
                continue;
            }

            // 选中重投
            foreach (var point in kvp.Value)
            {
                ClickCaptureArea(point.X + _assets.RollPhaseDiceMats[kvp.Key].Width / 2,
                    point.Y + _assets.RollPhaseDiceMats[kvp.Key].Height / 2);
                Sleep(100);
            }
        }

        return true;
    }

    /// <summary>
    ///  选择手牌/重投骰子 确认
    /// </summary>
    public bool ClickConfirm()
    {
        using var ra = CaptureGameRectArea();
        var foundRectArea = ra.Find(GetRecognitionObject("ConfirmButton", ra));
        if (!foundRectArea.IsEmpty())
        {
            foundRectArea.Click();
            foundRectArea.Dispose();
            return true;
        }

        return false;
    }

    public void ReRollDice(params ElementalType[] holdElementalTypes)
    {
        // 3.重投骰子
        _logger.LogInformation("等待5s投骰动画...");

        var msg = holdElementalTypes.Aggregate(" ",
            (current, elementalType) => current + (elementalType.ToChinese() + " "));

        _logger.LogInformation("保留{Msg}骰子", msg);
        Sleep(5000);
        var retryCount = 0;
        // 保留 x、万能 骰子
        while (!RollPhaseReRoll(holdElementalTypes))
        {
            retryCount++;

            if (IsDuelEnd())
            {
                throw new SoloTaskAbortException(SoloTaskResult.Success("对战已结束,停止自动打牌！"));
            }

            //MyLogger.Debug("识别骰子数量不正确,第{}次重试中...", retryCount);
            Sleep(500);
            if (retryCount > 35)
            {
                throw new System.Exception("识别骰子数量不正确,重试超时,停止自动打牌！");
            }
        }

        ClickConfirm();
        _logger.LogInformation("选择需要重投的骰子后点击确认完毕");

        Sleep(1000);
        // 鼠标移动到中心
        ClickGameWindowCenter();

        _logger.LogInformation("等待5s对方重投");
        Sleep(5000);
    }

    public Point MakeOffset(Point p)
    {
        var rect = _runtime.SystemInfo.CaptureAreaRect;
        return new Point(rect.X + p.X, rect.Y + p.Y);
    }

    /// <summary>
    /// 计算当前有哪些骰子
    /// </summary>
    /// <returns></returns>
    public Dictionary<string, int> ActionPhaseDice()
    {
        using var srcMat = CaptureGameMat();
        Cv2.CvtColor(srcMat, srcMat, ColorConversionCodes.BGRA2BGR);
        // 切割图片后再识别 加快速度 位置没啥用，所以切割后比较方便
        using var rightMat = CutRight(srcMat, srcMat.Width / 5);
        var dictionary =
            FindMultiPicFromOneImage2OneByOne(rightMat, _actionPhaseDiceMats, 0.7);

        var msg = "";
        var result = new Dictionary<string, int>();
        foreach (var kvp in dictionary)
        {
            result.Add(kvp.Key, kvp.Value.Count);
            msg += $"{kvp.Key.ToElementalType().ToChinese()} {kvp.Value.Count}| ";
        }

        _logger.LogInformation("当前骰子状态：{Res}", msg);
        return result;
    }

    /// <summary>
    ///  烧牌
    /// </summary>
    public void ActionPhaseElementalTuning(int currentCardCount)
    {
        var rect = _runtime.SystemInfo.CaptureAreaRect;
        var m = InputHub.Foreground.Mouse;
        ClickExtension.Click(rect.X + rect.Width / 2d, rect.Y + rect.Height - 50);
        Sleep(1500);
        if (currentCardCount == 1)
        {
            // 最后一张牌在右侧，而不是中间
            ClickExtension.Move(rect.X + rect.Width / 2d + 120, rect.Y + rect.Height - 50);
        }

        m.LeftButtonDown();
        Sleep(100);
        m = ClickExtension.Move(rect.X + rect.Width - 50, rect.Y + rect.Height / 2d);
        Sleep(100);
        m.LeftButtonUp();
    }

    /// <summary>
    /// 月之五伊涅芙会导致手牌不可调和，根据传入的手牌数量，从左往右尝试
    /// </summary>
    private bool ActionPhaseElementalTuningAlternatives(int currentCardCount)
    {
        var rect = _runtime.SystemInfo.CaptureAreaRect;
        var info = _runtime.SystemInfo;
        var m = InputHub.Foreground.Mouse;

        var startY = rect.Y + rect.Height - 50;
        var endX = rect.X + rect.Width - 50;
        var endY = rect.Y + rect.Height / 2d;

        // 手牌数量对应的起点（中心）和间距
        var table = new Dictionary<int, (double startX, double spacing)>
        {
            {10, (570.0,    120.0)},
            {9,  (570.0,    130.0)},
            {8,  (600.0,    145.0)},
            {7,  (630.0,    160.0)},
            {6,  (620.0,    200.0)},
            {5,  (720.0,    200.0)},
            {4,  (820.0,    200.0)},
            {3,  (920.0,    200.0)},
            {2,  (1020.0,   200.0)},
            {1,  (1120.0,   200.0)}
        };

        if (!table.ContainsKey(currentCardCount))
        {
            _logger.LogWarning("未找到手牌数量对应的起始位置配置: {Count}", currentCardCount);
            return false;
        }

        var (startX, spacing) = table[currentCardCount];

        // 先点中间位置，确保牌是展开状态
        ClickExtension.Click(rect.X + rect.Width / 2d, rect.Y + rect.Height - 50);
        Sleep(1500);

        // 从左往右尝试
        for (int idx = 0; idx < currentCardCount; idx++)
        {
            var x = rect.X + startX * info.AssetScale + idx * spacing * info.AssetScale;

            ClickExtension.Click(x, startY);
            Sleep(500);

            m.LeftButtonDown();
            Sleep(100);
            m = ClickExtension.Move(endX, endY);
            Sleep(100);
            m.LeftButtonUp();

            // 等待动画并确认
            Sleep(1200);
            if (ActionPhaseElementalTuningConfirm())
            {
                return true;
            }

            _logger.LogWarning("烧牌位置尝试失败，手牌数:{Count}，位置索引:{Idx}", currentCardCount, idx);
            ClickGameWindowCenter(); // 复位
            Sleep(1000);
        }

        return false;
    }

    /// <summary>
    ///  烧牌确认（元素调和按钮）
    /// </summary>
    public bool ActionPhaseElementalTuningConfirm()
    {
        var ra = CaptureGameRectArea();
        // Cv2.ImWrite("log\\" + DateTime.Now.ToString("yyyy-MM-dd HH：mm：ss：ffff") + ".png", ra.SrcMat);
        var foundRectArea = ra.Find(GetRecognitionObject("ElementalTuningConfirmButton", ra));
        if (!foundRectArea.IsEmpty())
        {
            foundRectArea.Click();
            return true;
        }

        return false;
    }

    /// <summary>
    /// 点击切人按钮
    /// </summary>
    /// <returns></returns>
    public void ActionPhasePressSwitchButton()
    {
        var info = _runtime.SystemInfo;
        var x = info.CaptureAreaRect.X + info.CaptureAreaRect.Width - 100 * info.AssetScale;
        var y = info.CaptureAreaRect.Y + info.CaptureAreaRect.Height - 120 * info.AssetScale;

        ClickExtension.Move(x, y).LeftButtonClick();
        Sleep(800); // 等待动画彻底弹出

        ClickExtension.Move(x, y).LeftButtonClick();
    }

    /// <summary>
    /// 使用技能
    /// </summary>
    /// <param name="skillIndex">技能编号,从右往左数,从1开始</param>
    /// <returns>元素骰子是否充足</returns>
    public bool ActionPhaseUseSkill(int skillIndex)
    {
        ClickGameWindowCenter(); // 复位
        Sleep(500);
        // 技能坐标写死 (w - 100 * n, h - 120)
        var info = _runtime.SystemInfo;
        var x = info.CaptureAreaRect.X + info.CaptureAreaRect.Width - 100 * info.AssetScale * skillIndex;
        var y = info.CaptureAreaRect.Y + info.CaptureAreaRect.Height - 120 * info.AssetScale;
        ClickExtension.Click(x, y);
        Sleep(1200); // 等待动画彻底弹出

        using var ra = CaptureGameRectArea();
        var foundRectArea = ra.Find(GetRecognitionObject("ElementalDiceLackWarning", ra));
        if (foundRectArea.IsEmpty())
        {
            // 多点几次保证点击到
            _logger.LogInformation("使用技能{SkillIndex}", skillIndex);
            ClickExtension.Click(x, y);
            Sleep(500);
            ClickGameWindowCenter(); // 复位
            return true;
        }

        return false;
    }

    /// <summary>
    /// 使用技能（元素骰子不够的情况下，自动烧牌）
    /// </summary>
    /// <param name="skillIndex">技能编号,从右往左数,从1开始</param>
    /// <param name="diceCost">技能消耗骰子数</param>
    /// <param name="elementalType">消耗骰子元素类型</param>
    /// <param name="duel">对局对象</param>
    /// <returns>手牌或者元素骰子是否充足</returns>
    public bool ActionPhaseAutoUseSkill(int skillIndex, int diceCost, ElementalType elementalType, Duel duel)
    {
        var dice9RetryCount = 0;
        var retryCount = 0;
        var diceStatus = ActionPhaseDice();
        while (true)
        {
            int dCount = diceStatus.Sum(x => x.Value);
            if (dCount != duel.CurrentDiceCount)
            {
                if (retryCount > 20)
                {
                    throw new System.Exception("骰子数量与预期不符，重试次数过多，可能出现了未知错误！");
                }

                if (dCount == 9 && duel.CurrentDiceCount == 8 && diceStatus[ElementalType.Omni.ToLowerString()] > 0)
                {
                    dice9RetryCount++;
                    if (dice9RetryCount > 5)
                    {
                        // 支援区存在 鲸井小弟 情况下骰子数量增加导致识别出错的问题 #1
                        // 5次重试后仍然是9个骰子并且至少有一个万能骰子，出现多识别的情况是很稀少的，此时可以基本认为 支援区存在 鲸井小弟
                        // TODO : 但是这个方法并不是100%准确，后续需要添加支援区判断
                        _logger.LogInformation("期望的骰子数量8，应为开局期望，重试多次后累计实际识别9个骰子的情况为5次");
                        duel.CurrentDiceCount = 9; // 修正当前骰子数量
                        break;
                    }
                }

                _logger.LogInformation("当前骰子数量{Count}与期望的骰子数量{Expect}不相等，重试", dCount, duel.CurrentDiceCount);
                diceStatus = ActionPhaseDice();
                retryCount++;
                Sleep(1000);
            }
            else
            {
                break;
            }
        }

        int needSpecifyElementDiceCount = diceCost - diceStatus[ElementalType.Omni.ToLowerString()] -
                                          diceStatus[elementalType.ToLowerString()];
        if (needSpecifyElementDiceCount > 0)
        {
            if (duel.CurrentCardCount < needSpecifyElementDiceCount)
            {
                _logger.LogInformation("当前手牌数{Current}小于需要烧牌数量{Expect}，无法释放技能", duel.CurrentCardCount,
                    needSpecifyElementDiceCount);
                return false;
            }

            _logger.LogInformation("当前需要的元素骰子数量不足{Cost}个，还缺{Lack}个，当前手牌数{Current}，烧牌", diceCost,
                needSpecifyElementDiceCount, duel.CurrentCardCount);

            for (var i = 0; i < needSpecifyElementDiceCount; i++)
            {
                _logger.LogInformation("- 烧第{Count}张牌", i + 1);

                // 尝试对当前手牌从左往右依次进行烧牌
                var tuned = ActionPhaseElementalTuningAlternatives(duel.CurrentCardCount);
                if (!tuned)
                {
                    _logger.LogWarning("所有手牌尝试烧牌均失败，取消释放技能");
                    return false;
                }

                Sleep(1000); // 烧牌动画
                ClickGameWindowCenter(); // 复位
                Sleep(500);
                duel.CurrentCardCount--;
                // 最后一张牌的回正速度较慢，多等一会
                if (duel.CurrentCardCount <= 1)
                {
                    ClickGameWindowCenter(); // 复位
                    Sleep(500);
                }
            }
        }

        return ActionPhaseUseSkill(skillIndex);
    }

    /// <summary>
    /// 回合结束
    /// </summary>
    public void RoundEnd()
    {
        using var ra = CaptureGameRectArea();
        ra.Find(GetRecognitionObject("RoundEndButton", ra), foundRectArea =>
        {
            foundRectArea.Click();
            Sleep(1000); // 有弹出动画
            foundRectArea.Click();
            Sleep(300);
        });

        ClickGameWindowCenter(); // 复位
    }

    /// <summary>
    /// 是否是再角色出战选择界面
    /// 可重试方法
    /// </summary>
    public void IsInCharacterPickRetryThrowable()
    {
        if (!IsInCharacterPick())
        {
            throw new RetryException("当前不在角色出战选择界面");
        }
    }

    /// <summary>
    /// 是否是再角色出战选择界面
    /// </summary>
    /// <returns></returns>
    public bool IsInCharacterPick()
    {
        using var ra = CaptureGameRectArea();
        return !ra.Find(GetRecognitionObject("InCharacterPick", ra)).IsEmpty();
    }

    /// <summary>
    /// 是否是我的回合
    /// </summary>
    /// <returns></returns>
    public bool IsInMyAction()
    {
        using var ra = CaptureGameRectArea();
        return !ra.Find(GetRecognitionObject("RoundEndButton", ra)).IsEmpty();
    }

    /// <summary>
    /// 是否是对方的回合
    /// </summary>
    /// <returns></returns>
    public bool IsInOpponentAction()
    {
        using var ra = CaptureGameRectArea();
        return !ra.Find(GetRecognitionObject("InOpponentAction", ra)).IsEmpty();
    }

    /// <summary>
    /// 是否是回合结算阶段
    /// </summary>
    /// <returns></returns>
    public bool IsEndPhase()
    {
        using var ra = CaptureGameRectArea();
        return !ra.Find(GetRecognitionObject("EndPhase", ra)).IsEmpty();
    }

    /// <summary>
    /// 出战角色是否被打倒
    /// </summary>
    /// <returns></returns>
    public bool IsActiveCharacterTakenOut()
    {
        using var ra = CaptureGameRectArea();
        return !ra.Find(GetRecognitionObject("CharacterTakenOut", ra)).IsEmpty();
    }

    /// <summary>
    /// 哪些出战角色被打倒了
    /// </summary>
    /// <returns>true 是已经被打倒</returns>
    public bool[] WhatCharacterDefeated(List<Rect> rects)
    {
        if (rects == null || rects.Count != 3)
        {
            throw new System.Exception("未能获取到我方角色卡位置");
        }

        using var greyMat = CaptureGameGreyMat();
        var pList = MatchTemplateHelper.MatchTemplateMulti(greyMat, _assets.CharacterDefeatedMat, 0.8);

        var res = new bool[3];
        foreach (var p in pList)
        {
            for (var i = 0; i < rects.Count; i++)
            {
                if (IsOverlap(rects[i],
                        new Rect(p.X, p.Y, _assets.CharacterDefeatedMat.Width, _assets.CharacterDefeatedMat.Height)))
                {
                    res[i] = true;
                }
            }
        }

        return res;
    }

    /// <summary>
    /// 判断矩形是否重叠
    /// </summary>
    /// <param name="rc1"></param>
    /// <param name="rc2"></param>
    /// <returns></returns>
    public bool IsOverlap(Rect rc1, Rect rc2)
    {
        if (rc1.X + rc1.Width > rc2.X &&
            rc2.X + rc2.Width > rc1.X &&
            rc1.Y + rc1.Height > rc2.Y &&
            rc2.Y + rc2.Height > rc1.Y
           )
        {
            return true;
        }
        else
        {
            return false;
        }
    }

    /// <summary>
    /// 是否对局完全结束
    /// </summary>
    /// <returns></returns>
    public bool IsDuelEnd()
    {
        using var ra = CaptureGameRectArea();
        return !ra.Find(GetRecognitionObject("ExitDuelButton", ra)).IsEmpty();
    }

    public Mat CutRight(Mat srcMat, int saveRightWidth)
    {
        srcMat = new Mat(srcMat, new Rect(srcMat.Width - saveRightWidth, 0, saveRightWidth, srcMat.Height));
        return srcMat;
    }

    /// <summary>
    /// 等待我的回合
    /// 我方角色可能在此期间阵亡
    /// </summary>
    public void WaitForMyTurn(Duel duel, int waitTime = 0)
    {
        if (waitTime > 0)
        {
            _logger.LogInformation("等待对方行动{Time}s", waitTime / 1000);
            Sleep(waitTime);
        }

        // 判断对方行动是否已经结束
        var retryCount = 0;
        var inMyActionCount = 0;
        while (true)
        {
            if (IsInMyAction())
            {
                if (IsActiveCharacterTakenOut())
                {
                    DoWhenCharacterDefeated(duel);
                }
                else
                {
                    // 多延迟2s // 保证被击败提示已经完成显示
                    inMyActionCount++;
                    if (inMyActionCount == 3)
                    {
                        break;
                    }
                }
            }
            else if (IsDuelEnd())
            {
                throw new SoloTaskAbortException(SoloTaskResult.Success("对战已结束,停止自动打牌！"));
            }

            retryCount++;
            if (retryCount >= 60)
            {
                throw new System.Exception("等待对方行动超时,停止自动打牌！");
            }

            _logger.LogInformation("对方仍在行动中,继续等待(次数{Count})...", retryCount);
            Sleep(1000);
        }
    }

    /// <summary>
    /// 等待对方回合 和 回合结束阶段
    /// 我方角色可能在此期间阵亡
    /// </summary>
    public void WaitOpponentAction(Duel duel)
    {
        var rd = new Random();
        Sleep(3000 + rd.Next(1, 1000));
        // 判断对方行动是否已经结束
        var retryCount = 0;
        while (true)
        {
            if (IsInOpponentAction())
            {
                _logger.LogInformation("对方仍在行动中,继续等待(次数{Count})...", retryCount);
            }
            else if (IsEndPhase())
            {
                _logger.LogInformation("正在回合结束阶段,继续等待(次数{Count})...", retryCount);
            }
            else if (IsInMyAction())
            {
                if (IsActiveCharacterTakenOut())
                {
                    DoWhenCharacterDefeated(duel);
                }
            }
            else if (IsDuelEnd())
            {
                throw new SoloTaskAbortException(SoloTaskResult.Success("对战已结束,停止自动打牌！"));
            }
            else
            {
                // 至少走三次判断才能确定对方行动结束
                if (retryCount > 2)
                {
                    break;
                }
                else
                {
                    _logger.LogError("等待对方回合 和 回合结束阶段 时程序未识别到有效内容(次数{Count})...", retryCount);
                }
            }

            retryCount++;
            if (retryCount >= 60)
            {
                throw new System.Exception("等待对方行动超时,停止自动打牌！");
            }

            Sleep(1000 + rd.Next(1, 500));
        }
    }

    /// <summary>
    /// 角色被打败后要切换角色
    /// </summary>
    /// <param name="duel"></param>
    /// <exception cref="SoloTaskAbortException">后续策略中没有可切换且存活的角色时抛出，携带失败结果</exception>
    public void DoWhenCharacterDefeated(Duel duel)
    {
        _logger.LogInformation("当前出战角色被打败，需要选择新的出战角色");
        var defeatedArray = WhatCharacterDefeated(duel.CharacterCardRects);

        for (var i = defeatedArray.Length - 1; i >= 0; i--)
        {
            duel.Characters[i + 1].IsDefeated = defeatedArray[i];
        }

        var orderList = duel.GetCharacterSwitchOrder();
        if (orderList.Count == 0)
        {
            throw new SoloTaskAbortException(SoloTaskResult.Failed("no_available_character",
                "后续行动策略中,已经没有可切换且存活的角色了,结束自动打牌(建议添加更多行动)"));
        }

        foreach (var j in orderList)
        {
            if (!duel.Characters[j].IsDefeated)
            {
                duel.Characters[j].SwitchWhenTakenOut(this);
                break;
            }
        }

        ClickGameWindowCenter();
        Sleep(2000); // 切人动画
    }

    public void AppendCharacterStatus(Character character, Mat greyMat, int hp = -2)
    {
        AppendCharacterStatus(character, greyMat, character.Area, hp);
    }

    /// <summary>按当前画面上的卡牌区域读取状态，保留待机卡位供切人使用。</summary>
    private void AppendCharacterStatus(Character character, Mat greyMat, Rect area, int hp)
    {
        // 截取出战角色区域扩展，钳位到图像边界防止越界
        var charRect = new Rect(area.X, area.Y, area.Width + 40, area.Height + 10).ClampTo(greyMat);
        using var characterMat = new Mat(greyMat, charRect);
        // 识别角色异常状态
        var pCharacterStatusFreeze = MatchTemplateHelper.MatchTemplate(characterMat, _assets.CharacterStatusFreezeMat,
            TemplateMatchModes.CCoeffNormed);
        if (pCharacterStatusFreeze != new Point())
        {
            character.StatusList.Add(CharacterStatusEnum.Frozen);
        }

        var pCharacterStatusDizziness = MatchTemplateHelper.MatchTemplate(characterMat,
            _assets.CharacterStatusDizzinessMat, TemplateMatchModes.CCoeffNormed);
        if (pCharacterStatusDizziness != new Point())
        {
            character.StatusList.Add(CharacterStatusEnum.Frozen);
        }

        // 识别角色能量
        var energyPointList =
            MatchTemplateHelper.MatchTemplateMulti(characterMat, _assets.CharacterEnergyOnMat, 0.8);
        character.EnergyByRecognition = energyPointList.Count;

        character.Hp = hp;

        _logger.LogInformation("当前出战{Character}", character);
    }

    public Character WhichCharacterActiveWithRetry(Duel duel)
    {
        // 检查角色是否被击败 // 这里又检查一次是因为最后一个角色存活的情况下，会自动出战
        var defeatedArray = WhatCharacterDefeated(duel.CharacterCardRects);
        for (var i = defeatedArray.Length - 1; i >= 0; i--)
        {
            duel.Characters[i + 1].IsDefeated = defeatedArray[i];
        }

        return WhichCharacterActiveByHpOcr(duel);
    }

    public Character WhichCharacterActiveByHpWord(Duel duel)
    {
        if (duel.CharacterCardRects == null || duel.CharacterCardRects.Count != 3)
        {
            throw new System.Exception("未能获取到我方角色卡位置");
        }

        using var srcMat = CaptureGameMat();

        int halfHeight = srcMat.Height / 2;
        using Mat bottomMat = new(srcMat, new Rect(0, halfHeight, srcMat.Width, srcMat.Height - halfHeight));

        var lowPurple = new Scalar(239, 239, 239);
        var highPurple = new Scalar(255, 255, 255);
        using Mat gray = OpenCvCommonHelper.Threshold(bottomMat, lowPurple, highPurple);

        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(15, 10),
            new OpenCvSharp.Point(-1, -1));
        Cv2.Dilate(gray, gray, kernel); //膨胀

        Cv2.FindContours(gray, out var contours, out _, RetrievalModes.External,
            ContourApproximationModes.ApproxSimple, null);

        if (contours.Length > 0)
        {
            // .Where(w => w.Width > 1 && w.Height >= 5)
            var rects = contours
                .Select(Cv2.BoundingRect)
                // 按照Y轴高度排序
                .OrderBy(r => r.Y)
                .ToList();

            // 第一个和角色卡重叠的矩形
            foreach (var rect in rects)
            {
                for (var i = 0; i < duel.CharacterCardRects.Count; i++)
                {
                    // 延长高度，确保能够相交
                    var rect1 = new Rect(rect.X, halfHeight + rect.Y, rect.Width + 20,
                        rect.Height + 20);
                    if (IsOverlap(rect1, duel.CharacterCardRects[i]) &&
                        halfHeight + rect.Y < duel.CharacterCardRects[i].Y)
                    {
                        // 首个相交矩形就是出战角色
                        duel.CurrentCharacter = duel.Characters[i + 1];
                        using var grayMat = new Mat();
                        Cv2.CvtColor(srcMat, grayMat, ColorConversionCodes.BGR2GRAY);
                        AppendCharacterStatus(duel.CurrentCharacter, grayMat);

                        Cv2.Rectangle(srcMat, rect1, Scalar.Yellow);
                        Cv2.Rectangle(srcMat, duel.CharacterCardRects[i], Scalar.Blue, 2);
                        OutputImage(duel, rects, bottomMat, halfHeight, "log\\active_character2_success.jpg");
                        return duel.CurrentCharacter;
                    }
                }
            }

            OutputImage(duel, rects, bottomMat, halfHeight, "log\\active_character2_no_overlap_error.jpg");
        }
        else
        {
            if (OutputImageWhenError)
            {
                Cv2.ImWrite("log\\active_character2_no_rects_error.jpg", gray);
            }
        }

        throw new RetryException("未识别到个出战角色");
    }

    /// <summary>在牌左上角查找血量徽标。上移和待机位置分别检查，以排除闪卡上的亮斑。</summary>
    private static bool HasHpCrest(Mat grey, Mat crest, Rect card, double threshold)
    {
        var bounds = new Rect(card.X - 19, card.Y - 8, 54, 30).ClampTo(grey);
        if (bounds.Width < crest.Width || bounds.Height < crest.Height)
        {
            return false;
        }

        using var band = new Mat(grey, bounds);
        return MatchTemplateHelper.MatchTemplateMulti(band, crest, threshold).Count > 0;
    }

    /// <summary>使用同一帧确认唯一出战角色，读取该角色的血量、充能与状态。</summary>
    private Character ReadActiveCharacterByCrest(Duel duel)
    {
        using var frame = _runtime.CaptureToRectArea();
        var grey = frame.CacheGreyMat;
        var crest = RecognitionAssets.Get("AutoGeniusInvokation", "CharacterHpUpper", grey.Width, grey.Height).TemplateImageGreyMat!;
        Character? active = null;
        Rect activeArea = default;
        var living = 0;
        var benchSeen = false;
        for (var i = 0; i < duel.CharacterCardRects.Count; i++)
        {
            var character = duel.Characters[i + 1];
            if (character.IsDefeated)
            {
                continue;
            }

            living++;
            var resting = duel.CharacterCardRects[i];
            var raised = new Rect(resting.X, resting.Y - _config.ActiveCharacterCardSpace, resting.Width, resting.Height);
            if (HasHpCrest(grey, crest, raised, 0.56))
            {
                if (active != null || HasHpCrest(grey, crest, resting, 0.56))
                {
                    throw new RetryException("血量徽标未确认出战角色");
                }

                active = character;
                activeArea = raised;
            }
            else
            {
                benchSeen |= HasHpCrest(grey, crest, resting, 0.34);
            }
        }

        if (active == null || (living > 1 && !benchSeen))
        {
            throw new RetryException("血量徽标未确认出战角色");
        }

        var hp = ReadActiveHp(frame.SrcMat, activeArea);
        AppendCharacterStatus(active, grey, activeArea, hp);
        duel.CurrentCharacter = active;
        return active;
    }

    /// <summary>读取已确认的出战牌血量。文字检测漏掉小数字时，在两种裁切范围内交叉核对。</summary>
    private int ReadActiveHp(Mat color, Rect activeArea)
    {
        var offset = _config.CharacterCardExtendHpRect;
        var bounds = new Rect(activeArea.X + offset.X, activeArea.Y + offset.Y, offset.Width, offset.Height).ClampTo(color);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return -2;
        }

        try
        {
            using var crop = new Mat(color, bounds);
            var ocr = OcrFactory.Paddle;
            if (TryParseHp(ocr.Ocr(crop), out var hp))
            {
                return hp;
            }

            // 小数字可能未被文字检测器框出。两次单行识别一致时才采信。
            if (crop.Width != offset.Width || crop.Height != offset.Height)
            {
                return -2;
            }

            using var digits = new Mat(crop, new Rect(5, 5, 44, 39));
            if (!TryParseHp(ocr.OcrWithoutDetector(digits), out hp))
            {
                return -2;
            }

            using var innerDigits = new Mat(crop, new Rect(7, 8, 35, 34));
            return TryParseHp(ocr.OcrWithoutDetector(innerDigits), out var other) && other == hp ? hp : -2;
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "未能读取出战角色的血量");
            return -2;
        }
    }

    /// <summary>只接受正整数。空结果、非数字和溢出均按原约定记作未识别。</summary>
    private static bool TryParseHp(string text, out int hp)
        => int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out hp) && hp > 0;

    public Character WhichCharacterActiveByHpOcr(Duel duel)
    {
        if (duel.CharacterCardRects == null || duel.CharacterCardRects.Count != 3)
        {
            throw new System.Exception("未能获取到我方角色卡位置");
        }

        var capture = _runtime.SystemInfo.ScaleMax1080PCaptureRect;
        if (capture.Width == 1920 && capture.Height == 1080)
        {
            return NewRetry.Do(() => ReadActiveCharacterByCrest(duel), TimeSpan.FromSeconds(0.3), 3);
        }

        using var imageRegion = _runtime.CaptureToRectArea();

        var hpArray = new int[3]; // 1 代表未出战 2 代表出战
        for (var i = 0; i < duel.CharacterCardRects.Count; i++)
        {
            if (duel.Characters[i + 1].IsDefeated)
            {
                // 已经被击败的角色肯定未出战
                hpArray[i] = 1;
                continue;
            }

            var cardRect = duel.CharacterCardRects[i];
            // 未出战角色的hp区域
            using var hpMat = new Mat(imageRegion.SrcMat, new Rect(cardRect.X + _config.CharacterCardExtendHpRect.X,
                cardRect.Y + _config.CharacterCardExtendHpRect.Y,
                _config.CharacterCardExtendHpRect.Width, _config.CharacterCardExtendHpRect.Height));
            var text = OcrFactory.Paddle.Ocr(hpMat);
            //Cv2.ImWrite($"log\\hp_n_{i}.jpg", hpMat);
            Debug.WriteLine($"角色{i}未出战HP位置识别结果{text}");
            if (!string.IsNullOrWhiteSpace(text))
            {
                // 说明这个角色未出战
                hpArray[i] = 1;
            }
            else
            {
                // 出战角色 HP 区域向上偏移，钳位到图像边界防止越界
                var activeHpRect = new Rect(
                    cardRect.X + _config.CharacterCardExtendHpRect.X,
                    cardRect.Y + _config.CharacterCardExtendHpRect.Y - _config.ActiveCharacterCardSpace,
                    _config.CharacterCardExtendHpRect.Width,
                    _config.CharacterCardExtendHpRect.Height).ClampTo(imageRegion.SrcMat);
                using var activeHpMat = new Mat(imageRegion.SrcMat, activeHpRect);
                text = OcrFactory.Paddle.Ocr(activeHpMat);
                //Cv2.ImWrite($"log\\hp_active_{i}.jpg", hpMat);
                Debug.WriteLine($"角色{i}出战HP位置识别结果{text}");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var hp = -2;
                    if (RegexHelper.FullNumberRegex().IsMatch(text))
                    {
                        hp = int.Parse(text);
                    }

                    hpArray[i] = 2;
                    duel.CurrentCharacter = duel.Characters[i + 1];
                    AppendCharacterStatus(duel.CurrentCharacter, imageRegion.CacheGreyMat, hp);
                    return duel.CurrentCharacter;
                }
            }
        }

        if (hpArray.Count(x => x == 1) == 2)
        {
            // 找到并不等1的
            var index = hpArray.ToList().FindIndex(x => x != 1);
            Debug.WriteLine($"通过OCR HP的方式没有识别到出战角色，但是通过排除法确认角色{index + 1}处于出战状态！");
            duel.CurrentCharacter = duel.Characters[index + 1];
            AppendCharacterStatus(duel.CurrentCharacter, imageRegion.CacheGreyMat);
            return duel.CurrentCharacter;
        }

        // 上面判断失效
        _logger.LogWarning("通过OCR HP的方式未识别到出战角色 {Array}", hpArray);
        return NewRetry.Do(() => WhichCharacterActiveByHpWord(duel), TimeSpan.FromSeconds(0.3), 2);
    }

    private static void OutputImage(Duel duel, List<Rect> rects, Mat bottomMat, int halfHeight, string fileName)
    {
        if (OutputImageWhenError)
        {
            foreach (var rect2 in rects)
            {
                Cv2.Rectangle(bottomMat, new OpenCvSharp.Point(rect2.X, rect2.Y),
                    new OpenCvSharp.Point(rect2.X + rect2.Width, rect2.Y + rect2.Height), Scalar.Red, 1);
            }

            foreach (var rc in duel.CharacterCardRects)
            {
                Cv2.Rectangle(bottomMat,
                    new Rect(rc.X, rc.Y - halfHeight, rc.Width, rc.Height), Scalar.Green, 1);
            }

            Cv2.ImWrite(fileName, bottomMat);
        }
    }

    /// <summary>
    /// 通过OCR识别当前骰子数量
    /// </summary>
    /// <returns></returns>
    public int GetDiceCountByOcr()
    {
        using var srcMat = CaptureGameGreyMat();
        using var diceCountMap = new Mat(srcMat, _config.MyDiceCountRect);
        var text = OcrFactory.Paddle.OcrWithoutDetector(diceCountMap);
        text = text.Replace(" ", "")
            .Replace("①", "1")
            .Replace("②", "2")
            .Replace("③", "3")
            .Replace("④", "4")
            .Replace("⑤", "5")
            .Replace("⑥", "6")
            .Replace("⑦", "7")
            .Replace("⑧", "8")
            .Replace("⑨", "9")
            .Replace("⑩", "10")
            .Replace("⑪", "11")
            .Replace("⑫", "12")
            .Replace("⑬", "13")
            .Replace("⑭", "14")
            .Replace("⑮", "15");
        if (string.IsNullOrWhiteSpace(text))
        {
            _logger.LogWarning("通过OCR识别当前骰子数量结果为空,无影响");
#if DEBUG
            Cv2.ImWrite($"log\\dice_count_empty{DateTime.Now:yyyy-MM-dd HH：mm：ss：ffff}.jpg", diceCountMap);
#endif
            return -10;
        }
        else if (RegexHelper.FullNumberRegex().IsMatch(text))
        {
            _logger.LogInformation("通过OCR识别当前骰子数量: {Text}", text);
            return int.Parse(text);
        }
        else
        {
            _logger.LogWarning("通过OCR识别当前骰子结果: {Text}", text);
#if DEBUG
            Cv2.ImWrite($"log\\dice_count_error_{DateTime.Now:yyyy-MM-dd HH：mm：ss：ffff}.jpg", diceCountMap);
#endif
            return -10;
        }
    }
}
