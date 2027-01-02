using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Core.Mask;
using OpenCvSharp;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using AutoFightParam = BetterGenshinImpact.GameTask.AutoFight.AutoFightParam;

namespace BetterGenshinImpact.GameTask.AutoFight.Model;

/// <summary>
/// 战斗中视觉识别配置（从 AutoFightParam 或全局配置集中获取）
/// </summary>
public sealed record VisualRecognitionConfig(
    int TargetingDetectionInterval = 50,
    bool DrawRecognitionResults = true,
    double LockLostWaitTime = 0.5,
    DamageNumberRecognitionMode DamageNumberRecognitionMode = DamageNumberRecognitionMode.Color);

/// <summary>
/// 战斗识别相关的通用工具函数
/// </summary>
public static class AvatarRecognition
{
    /// <summary>
    /// 当前战斗的 AutoFightParam（由 AutoFightTask/AutoFightJsonTask 在 Start 开头设置），
    /// 用于让 <see cref="GetVisualRecognitionConfig"/> 优先读取逐队伍配置而非全局配置。
    /// AsyncLocal 会沿 async 调用链自动传递，包括 <see cref="Task.Run"/> 创建的后台任务。
    /// </summary>
    private static readonly AsyncLocal<AutoFightParam?> _currentAutoFightParam = new();

    /// <summary>
    /// 索敌叠加层目标框共享画笔（避免每帧新建 Pen 导致 GDI+ 句柄抖动）
    /// </summary>
    private static readonly System.Drawing.Pen _targetPen = new(System.Drawing.Color.LimeGreen, 2);

    /// <summary>
    /// 设置当前战斗参数，后续的视觉配置读取将优先使用此参数中的值而非全局配置。
    /// 应在 Start 开头调用，并在 Start 的 finally 中调用 <see cref="ClearCurrentAutoFightParam"/> 清理。
    /// </summary>
    public static void SetCurrentAutoFightParam(AutoFightParam? param) => _currentAutoFightParam.Value = param;

    /// <summary>
    /// 清除当前战斗参数，后续视觉配置回退到全局配置。
    /// </summary>
    public static void ClearCurrentAutoFightParam() => _currentAutoFightParam.Value = null;

    /// <summary>
    /// 清除传奇血条追踪状态。每次新战斗开始时应调用，避免上一场战斗
    /// 已累积的阈值在新战斗的普通血条上被误判为传奇血条。
    /// </summary>
    public static void ClearLegendaryBarTracker()
    {
        lock (_legendaryBarLock)
        {
            _legendaryBarTracker.Clear();
        }
    }

    /// <summary>
    /// 排他锁：保护持续索敌的"检查+MoveMouseBy"与独占操作的 BeginExclusiveOperation/Dispose 互斥，
    /// 解决 volatile bool 的 check-then-act 竞态。
    /// </summary>
    private static readonly object _seekLock = new();

    /// <summary>
    /// 持续索敌跳过引用计数：&gt;0 表示至少有一个独占视角操作正在进行，
    /// 持续索敌循环应跳过本帧。使用引用计数支持嵌套独占操作。
    /// </summary>
    private static int _skipSeekCount;

    /// <summary>
    /// 开始独占视角操作（引用计数 +1，含锁保证互斥）。
    /// 返回的 <see cref="SkipSeekScope"/> 在 Dispose 时自动递减计数。
    /// 使用方应通过 using 语句确保异常安全。
    /// </summary>
    internal static SkipSeekScope BeginExclusiveOperation()
    {
        lock (_seekLock)
        {
            _skipSeekCount++;
        }
        return new SkipSeekScope();
    }

    /// <summary>
    /// 独占操作作用域。Dispose 时自动递减排他计数（锁内递减保证互斥）。
    /// </summary>
    internal readonly struct SkipSeekScope : IDisposable
    {
        public void Dispose()
        {
            lock (_seekLock)
            {
                _skipSeekCount--;
            }
        }
    }

    /// <summary>
    /// 配置根。静态工具类没有创建方可以传配置，暂时读配置根（见 task-context-removal.md 第 5 节）
    /// </summary>
    private static AllConfig Config => ConfigService.Config!;

    /// <summary>
    /// 传奇血条动态追踪字典：(xBin, yBin) → 连续出现计数。
    /// x 以 5px 粒度分箱（传奇血条左侧坐标相对稳定），y 以 2px 粒度分箱。
    /// 按 y 分层使用不同阈值判定传奇：
    ///   y &lt; 100 → 连续 2 帧判传奇
    ///   y 100-200 → 连续 4 帧判传奇
    ///   y ≥ 200 → 连续 10 帧判传奇
    /// </summary>
    private static readonly Dictionary<(int xBin, int yBin), int> _legendaryBarTracker = new();
    private static readonly object _legendaryBarLock = new();
    private const int LegendaryBarMaxCount = 10;

    /// <summary>
    /// 更新传奇血条动态追踪状态。
    /// 对全部血条的 (x, y) 进行帧间连续性追踪，连续出现达到对应阈值后标记为传奇。
    /// 允许1帧容错：某帧未出现时计数递减而非直接清零。
    /// </summary>
    private static void UpdateLegendaryBarTracker(IEnumerable<(int x, int y)> bars)
    {
        lock (_legendaryBarLock)
        {
            var currentBins = bars.Select(b => (xBin: b.x / 5 * 5, yBin: b.y / 2 * 2))
                                  .ToHashSet();

            // 存在：递增（上限为最大阈值）
            foreach (var bin in currentBins)
            {
                if (_legendaryBarTracker.TryGetValue(bin, out var cnt))
                    _legendaryBarTracker[bin] = Math.Min(cnt + 1, LegendaryBarMaxCount);
                else
                    _legendaryBarTracker[bin] = 1;
            }

            // 不存在：递减（1帧容错），归零则移除
            foreach (var bin in _legendaryBarTracker.Keys.ToArray())
            {
                if (!currentBins.Contains(bin))
                {
                    _legendaryBarTracker[bin]--;
                    if (_legendaryBarTracker[bin] <= 0)
                        _legendaryBarTracker.Remove(bin);
                }
            }
        }
    }

    /// <summary>
    /// 判断指定 (x, y) 坐标的血条是否为传奇血条。
    /// y &lt; 100 连续 2 帧判传奇；y 100-200 连续 4 帧判传奇；y ≥ 200 连续 10 帧判传奇。
    /// </summary>
    /// <param name="x">血条左侧坐标</param>
    /// <param name="y">血条顶部坐标</param>
    /// <param name="assetScale">血条所在截图的素材缩放比例</param>
    public static bool IsLegendaryBar(int x, int y, double assetScale)
    {
        lock (_legendaryBarLock)
        {
            if (!_legendaryBarTracker.TryGetValue((x / 5 * 5, y / 2 * 2), out var cnt))
                return false;

            int threshold = y < (int)(100 * assetScale) ? 2
                          : y < (int)(200 * assetScale) ? 4
                          : 10;
            return cnt >= threshold;
        }
    }

    /// <summary>
    /// 检测屏幕中的红色血条（连通域分析）
    /// </summary>
    /// <param name="runtime">未传入截图时用于截图的运行环境，同时提供素材缩放比例</param>
    /// <param name="existingCapture">已有截图，由调用方负责释放</param>
    public static List<(int x, int y, int width, int height)> FindBloodBars(GameRuntime runtime, ImageRegion? existingCapture = null)
    {
        var results = new List<(int x, int y, int width, int height)>();
        // 资源缩放比例
        var assetScale = runtime.SystemInfo.AssetScale;

        var selfCapture = existingCapture == null ? runtime.CaptureToRectArea() : null;
        using (selfCapture)
        {
            var image = existingCapture ?? selfCapture!;
            var bloodLower = new Scalar(255, 90, 90); // BGR 红色

            using var cropped = image.DeriveCrop(0, 0, (int)(1500 * assetScale), (int)(900 * assetScale));
            using Mat mask = OpenCvCommonHelper.Threshold(
                cropped.SrcMat, bloodLower);

            using Mat labels = new Mat();
            using Mat stats = new Mat();
            using Mat centroids = new Mat();

            int numLabels = Cv2.ConnectedComponentsWithStats(
                mask, labels, stats, centroids,
                connectivity: PixelConnectivity.Connectivity4, ltype: MatType.CV_32S);

            for (int i = 1; i < numLabels; i++)
            {
                using Mat row = stats.Row(i);
                if (row.GetArray(out int[] arr))
                {
                    int x = arr[0], y = arr[1], width = arr[2], height = arr[3];
                    results.Add((x, y, width, height));
                }
            }

            // 自动更新传奇血条动态追踪（排除左侧 UI 区域 x<=200，避免队伍头像等红色元素被误计为传奇血条）
            UpdateLegendaryBarTracker(results.Where(r => r.x > (int)(200 * assetScale)).Select(r => (r.x, r.y)));

            return results;
        }
    }

    /// <summary>
    /// 获取视觉识别相关配置项。
    /// 调用方通过此方法获取配置，而非直接读取全局 config，确保配置访问集中管理。
    /// </summary>
    public static VisualRecognitionConfig GetVisualRecognitionConfig()
    {
        var param = _currentAutoFightParam.Value;
        if (param != null)
        {
            return new VisualRecognitionConfig(
                Math.Clamp(param.TargetingDetectionInterval, 1, 200),
                param.DrawRecognitionResults,
                param.LockLostWaitTime,
                param.DamageNumberRecognitionMode);
        }

        var config = Config.AutoFightConfig;
        return new VisualRecognitionConfig(
            Math.Clamp(config.TargetingDetectionInterval, 1, 200),
            config.DrawRecognitionResults,
            config.LockLostWaitTime,
            config.DamageNumberRecognitionMode);
    }

    /// <summary>
    /// 根据配置的伤害数字识别模式寻找伤害数字/反应文字。
    ///   - Disabled：直接返回 null
    ///   - Ocr：使用 OCR 识别
    ///   - Color：使用颜色分析识别
    /// 配置来源：<see cref="GetVisualRecognitionConfig"/>
    /// </summary>
    /// <param name="runtime">未传入截图时用于截图的运行环境，同时提供素材缩放比例</param>
    /// <param name="existingCapture">已有截图，由调用方负责释放</param>
    public static (int centerX, int centerY, string text, int x, int y, int width, int height)? FindDamageNumber(GameRuntime runtime, ImageRegion? existingCapture = null)
    {
        var mode = GetVisualRecognitionConfig().DamageNumberRecognitionMode;
        switch (mode)
        {
            case DamageNumberRecognitionMode.Disabled:
                return null;
            case DamageNumberRecognitionMode.Color:
                return FindDamageNumberByColor(runtime, existingCapture);
            case DamageNumberRecognitionMode.Ocr:
            default:
                return FindDamageNumberByOcr(runtime, existingCapture);
        }
    }

    /// <summary>
    /// OCR 寻找伤害数字/反应文字作为追踪目标（备用寻敌）。
    /// 在 450,240-1600,900 区域 OCR，过滤条件：
    ///   - 有效项1：排除首位 '+'，去除非数字后纯数字 ≥4 位
    ///   - 有效项2：文本包含反应关键词（免疫/蒸发/感电/结晶/扩散/绽放/冻结/超载/融化/燃烧/超导/激化），跳过数字过滤
    /// 按 h²×文本字数 加权得到中心坐标，返回离加权中心最近的有效项。
    /// </summary>
    private static (int centerX, int centerY, string text, int x, int y, int width, int height)? FindDamageNumberByOcr(GameRuntime runtime, ImageRegion? existingCapture = null)
    {
        // 资源缩放比例
        var assetScale = runtime.SystemInfo.AssetScale;
        var selfCapture = existingCapture == null ? runtime.CaptureToRectArea() : null;
        using (selfCapture)
        {
            var ra = existingCapture ?? selfCapture!;
            var ocrResults = ra.FindMulti(RecognitionObject.Ocr((int)(450 * assetScale), (int)(240 * assetScale), (int)(1150 * assetScale), (int)(660 * assetScale)));

            string[] reactionKeywords = ["免疫", "蒸发", "感电", "结晶", "扩散", "绽放", "冻结", "超载", "融化", "燃烧", "超导", "激化"];
            var validItems = new List<(int cx, int cy, int area, string text, int x, int y, int w, int h)>();

            foreach (var r in ocrResults)
            {
                var text = r.Text?.Trim();
                if (string.IsNullOrEmpty(text)) continue;

                // 有效项2：反应关键词（跳过所有过滤）
                if (reactionKeywords.Any(k => text.Contains(k)))
                {
                    validItems.Add((r.X + r.Width / 2, r.Y + r.Height / 2, r.Height * r.Height * text.Length, text, r.X, r.Y, r.Width, r.Height));
                    continue;
                }

                // 有效项1：排除 '+' 开头
                if (text[0] == '+') continue;

                // 去除非数字，纯数字 ≥4 位
                var digits = new string(text.Where(char.IsDigit).ToArray());
                if (digits.Length >= 4)
                {
                    validItems.Add((r.X + r.Width / 2, r.Y + r.Height / 2, r.Height * r.Height * text.Length, text, r.X, r.Y, r.Width, r.Height));
                }
            }

            if (validItems.Count == 0) return null;

            int totalArea = validItems.Sum(i => i.area);
            if (totalArea == 0) return null;

            double avgX = (double)validItems.Sum(i => i.cx * i.area) / totalArea;
            double avgY = (double)validItems.Sum(i => i.cy * i.area) / totalArea;

            var closest = validItems.OrderBy(i => Math.Abs(i.cx - avgX) + Math.Abs(i.cy - avgY)).First();

            return (closest.cx, closest.cy, closest.text, closest.x, closest.y, closest.w, closest.h);
        }
    }

    /// <summary>
    /// 颜色分析模式：在 450,240-1600,900 区域内查找固定颜色的像素，
    /// 经连通域分析后舍弃高度小于20的区域，返回加权中心。
    /// </summary>
    private static (int centerX, int centerY, string text, int x, int y, int width, int height)? FindDamageNumberByColor(GameRuntime runtime, ImageRegion? existingCapture = null)
    {
        // 资源缩放比例
        var assetScale = runtime.SystemInfo.AssetScale;
        var selfCapture = existingCapture == null ? runtime.CaptureToRectArea() : null;
        using (selfCapture)
        {
            var ra = existingCapture ?? selfCapture!;

            // 目标颜色 (RGB)
            Scalar[] targetColors =
            [
                new(225, 155, 255), // 雷 #E19BFF
                new(153, 255, 255), // 冰 #99FFFF
                new(51, 204, 255),  // 水 #33CCFF
                new(102, 255, 204), // 风 #66FFCC
                new(255, 155, 0),   // 火 #FF9B00
                new(0, 234, 82),    // 草 #00EA52
                new(255, 204, 102), // 岩 #FFCC66
            ];

            int roiX = (int)(450 * assetScale);
            int roiY = (int)(240 * assetScale);
            int roiW = (int)(1150 * assetScale);
            int roiH = (int)(660 * assetScale);

            using var cropped = ra.DeriveCrop(roiX, roiY, roiW, roiH);
            using var rgbMat = new Mat();
            Cv2.CvtColor(cropped.SrcMat, rgbMat, ColorConversionCodes.BGR2RGB);

            using var combinedMask = new Mat(cropped.SrcMat.Size(), MatType.CV_8UC1, Scalar.All(0));

            foreach (var color in targetColors)
            {
                using var mask = new Mat();
                Cv2.InRange(rgbMat, color, color, mask);
                Cv2.BitwiseOr(combinedMask, mask, combinedMask);
            }

            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            var numLabels = Cv2.ConnectedComponentsWithStats(combinedMask, labels, stats, centroids,
                connectivity: PixelConnectivity.Connectivity4, ltype: MatType.CV_32S);

            if (numLabels <= 1) return null;

            var validItems = new List<(int cx, int cy, int area, int x, int y, int w, int h)>();
            for (int i = 1; i < numLabels; i++)
            {
                int x = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
                int y = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
                int width = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
                int height = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);

                if (height < (int)(20 * assetScale)) continue;

                int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
                validItems.Add((x + width / 2 + roiX, y + height / 2 + roiY, area, x + roiX, y + roiY, width, height));
            }

            if (validItems.Count == 0) return null;

            int totalArea = validItems.Sum(i => i.area);
            if (totalArea == 0) return null;

            double avgX = (double)validItems.Sum(i => i.cx * i.area) / totalArea;
            double avgY = (double)validItems.Sum(i => i.cy * i.area) / totalArea;

            var closest = validItems.OrderBy(i => Math.Abs(i.cx - avgX) + Math.Abs(i.cy - avgY)).First();

            return (closest.cx, closest.cy, "", closest.x, closest.y, closest.w, closest.h);
        }
    }

    /// <summary>
    /// 战斗中持续索敌循环：在战斗过程中持续尝试面朝敌人。
    /// 受 EnableCombatTargeting 配置项控制总开关。
    /// 当 SkipSeek 为 true 时（如部分角色重击索敌期间）跳过本帧。
    /// </summary>
    /// <param name="runtime">截图与输入所用的运行环境</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="isFightEnd">战斗是否已结束（外部标志，为 true 时退出循环）</param>
    public static async Task ContinuousTargetingLoopAsync(
        GameRuntime runtime,
        CancellationToken ct,
        Func<bool>? isFightEnd = null)
    {
        var dpi = runtime.SystemInfo.DpiScale;
        // 资源缩放比例
        var assetScale = runtime.SystemInfo.AssetScale;
        var visConfig = GetVisualRecognitionConfig();
        var frameIntervalMs = visConfig.TargetingDetectionInterval;
        var drawResults = visConfig.DrawRecognitionResults;
        var lockLostWaitTime = visConfig.LockLostWaitTime;
        DateTime? lastSeenTargetTime = null;  // 最后找到目标的时间（null = 从未找到）
        // 取自截图区域，收尾清理时截图已释放，所以单独保存
        IMaskWindowDrawingBoard drawingBoard = NullMaskWindowDrawingBoard.Instance;

        try
        {
            while (!ct.IsCancellationRequested && !(isFightEnd?.Invoke() ?? false))
            {
                // 快速路径：排他计数 > 0 时跳过本轮，避免不必要的截图开销
                if (Volatile.Read(ref _skipSeekCount) > 0)
                {
                    await Task.Delay(frameIntervalMs, ct);
                    continue;
                }

                using (var capture = runtime.CaptureToRectArea())
                {
                    drawingBoard = capture.DrawingBoard;
                    int preAimX = (int)(capture.Width * 0.5);
                    int preAimY = (int)(capture.Height * (480.0 / 1080.0));

                    // 不在主界面时跳过本轮（避免菜单/地图/对话等界面下误操作；秘境中左上角没有派蒙图标不算主界面）
                    if (!Bv.IsInMainUi(capture) && !Bv.IsInDomain(capture))
                    {
                        await Task.Delay(frameIntervalMs, ct);
                        continue;
                    }

                    // 1. 血条识别：检测红色血条并过滤左侧 UI 区域 (x > 200)
                    var bars = FindBloodBars(runtime, capture);
                    var valid = bars.Where(b => b.x > (int)(200 * assetScale)).ToList();

                    var drawList = new List<MaskWindowDrawingShape>();

                    bool hasLegendaryBar = valid.Any(b => IsLegendaryBar(b.x, b.y, assetScale));

                    // 2. 血条追踪：存在有效普通血条且无传奇时，朝最近血条方向移动鼠标
                    if (valid.Count > 0 && !hasLegendaryBar)
                    {
                        lastSeenTargetTime = DateTime.UtcNow;
                        var nearest = valid.OrderBy(b =>
                            Math.Abs((b.x + b.width / 2) - preAimX) +
                            Math.Abs((b.y + b.height / 2) - preAimY)).First();
                        var offsetX = (nearest.x + nearest.width / 2) - preAimX;
                        var offsetY = (nearest.y + nearest.height / 2) - preAimY;
                        lock (_seekLock)
                        {
                            if (_skipSeekCount > 0) continue;
                            InputHub.Foreground.Mouse.MoveMouseBy(
                                (int)(offsetX * 0.35 * dpi), (int)(offsetY * 0.25 * dpi));
                        }

                        // 叠加层：最近血条绿色粗框，其余红色细框
                        if (drawResults)
                        {
                            foreach (var b in valid)
                            {
                                var rect = new OpenCvSharp.Rect(b.x, b.y, b.width, b.height);
                                bool isTarget = b.x == nearest.x && b.y == nearest.y &&
                                                b.width == nearest.width && b.height == nearest.height;
                                drawList.Add(capture.ToMaskWindowDrawingRect(rect,
                                    isTarget
                                        ? _targetPen
                                        : null));
                            }
                        }
                    }
                    else
                    {
                        // 3. 伤害数字追踪：血条无效时尝试通过伤害数字/反应文字定位
                        var damageResult = FindDamageNumber(runtime, capture);
                        if (damageResult.HasValue)
                        {
                            var (dcx, dcy, _, dx, dy, dw, dh) = damageResult.Value;
                            lastSeenTargetTime = DateTime.UtcNow;
                            var offsetX = dcx - preAimX;
                            var offsetY = dcy - preAimY;
                            lock (_seekLock)
                            {
                                if (_skipSeekCount > 0) continue;
                                InputHub.Foreground.Mouse.MoveMouseBy(
                                    (int)(offsetX * 0.35 * dpi), (int)(offsetY * 0.25 * dpi));
                            }

                            // 叠加层：伤害数字区域绿色框
                            if (drawResults)
                            {
                                drawList.Add(capture.ToMaskWindowDrawingRect(
                                    new OpenCvSharp.Rect(dx, dy, dw, dh),
                                    _targetPen));
                            }
                        }

                        // 4. 脱锁旋转：血条和伤害数字都找不到时，脱锁等待后旋转视角
                        if (!damageResult.HasValue)
                        {
                            // 从未找到过目标，或距离上次找到已超过脱锁等待时间 → 开始旋转
                            if (!lastSeenTargetTime.HasValue ||
                                (DateTime.UtcNow - lastSeenTargetTime.Value).TotalSeconds >= lockLostWaitTime)
                            {
                                lock (_seekLock)
                                {
                                    if (_skipSeekCount > 0) continue;
                                    InputHub.Foreground.Mouse.MoveMouseBy((int)(250 * dpi), 0);
                                }
                            }
                        }
                    }

                    // 提交叠加层
                    drawingBoard.Set("ContinuousTargeting", drawList);
                }

                // 按配置的索敌识别间隔等待
                await Task.Delay(frameIntervalMs, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            // 退出时释放所有按键、点按中键回正视角、清除叠加层
            // 注意：清理阶段使用 CancellationToken.None，因为 ct 可能在到此之前已被取消，
            // 若使用已取消的 token 会导致 Task.Delay 抛出异常，跳过中键复位和叠加层清理。
            InputHub.ReleaseAll();
            await Task.Delay(50, CancellationToken.None);
            // 正常结束也会取消索敌令牌。延时后只在原游戏窗口仍可操作时回正。
            if (!runtime.IsStopping && RedArrowControl.WindowReady(runtime.Window) && !RunnerContext.Instance.IsSuspend)
                runtime.Input.Foreground.Mouse.MiddleButtonClick();
            drawingBoard.Clear("ContinuousTargeting");
        }
    }

    /// <summary>
    /// 识别屏幕中所有红色箭头，返回每个箭头到屏幕中心连线的角度（度）。
    /// 识别到几个箭头返回几个角度，未识别到返回空列表。
    /// 角度约定：以屏幕坐标为准，右方为 0°，上方为 -90°，向下为正。
    /// 识别步骤（1080p 基准，按截图宽度缩放）：
    ///   1. 只在预计算环带的扫描线内分类：血条 (255,90,90)±5 显式排除；箭头色带 r>240、G∈[40,115]、B∈[70,138]、B-G≥-15、R-G 和 R-B 均 ≥110
    ///      （半透明混合后随背景色变化，G 上限 115/B 上限 138 覆盖暗背景与偏蓝背景）
    ///   2. 环带范围：像素距环心距离与四阶傅里叶拟合半径 r(φ) 之差 ≤50px
    ///   3. 3×3 闭运算合并箭头的两部分（内尖菱形 + 外包箭头）
    ///   4. 连通域（面积 ≥10）
    ///   5. 内尖/外尖判定：MinD∈[Ring-18,Ring-4] / MaxD∈[Ring+6,Ring+20] 且腰宽 MaxW≥18（排除固定方块/横条等非箭头）
    ///   6. 箭头组合：内尖外尖同域（both）、角度差≤6° 的 innerOnly+outerOnly 配对、
    ///      血条遮挡分支（对应环带内血条像素 ≥5 时仅一侧尖也可判为箭头）
    /// </summary>
    /// <param name="existingCapture">已有截图（避免二次截图）</param>
    /// <param name="arrowRects">可选：非 null 时填充每个箭头的外接矩形（供绘制）</param>
    internal static List<double> FindRedArrowAngles(ImageRegion existingCapture, List<Rect>? arrowRects = null) =>
        AnalyzeRedArrows(existingCapture.SrcMat, arrowRects);

    /// <summary>
    /// 红色箭头连通域（识别中间结构）
    /// </summary>
    private sealed class RedArrowComp
    {
        // 像素按连通域遍历顺序保存，位置编码为 y * width + x。
        public readonly List<int> Pix = new();
        // 相对屏幕中心的径向范围、质心方向、拟合半径及最大腰宽。
        public double MinD = double.MaxValue, MaxD = 0;
        public double Phi, Ring;
        public double MaxW;
        // 内外尖判定和包围盒。
        public bool HasInner, HasOuter;
        public int MinX = int.MaxValue, MaxX = -1, MinY = int.MaxValue, MaxY = -1;
    }

    // 傅里叶4阶环拟合系数（1080p 基准，环心相对屏幕中心 (960,540) 偏移约 26px）
    // r(φ) = a0 + Σ(a_k·cos(kφ) + b_k·sin(kφ))
    private static double RingR(double phi, double sc)
    {
        double v = 462.60;
        v += -0.72 * Math.Cos(phi) + -26.55 * Math.Sin(phi);
        v += 41.49 * Math.Cos(2 * phi) + 0.10 * Math.Sin(2 * phi);
        v += 0.17 * Math.Cos(3 * phi) + -2.63 * Math.Sin(3 * phi);
        v += 4.09 * Math.Cos(4 * phi) + -0.27 * Math.Sin(4 * phi);
        return v * sc;
    }

    // 当前行落在拟合环带内的连续区间，左闭右开。
    internal readonly record struct ArrowSpan(int Y, int Start, int End);
    // 按截图尺寸缓存的扫描线查找表。
    private sealed record ArrowPlan(int Width, int Height, ArrowSpan[] Rows);
    // 只缓存最近一个尺寸，避免多分辨率切换时表常驻。
    private static ArrowPlan? _arrowPlan;

    // 只保留最近一个尺寸。每次识别持有自己的不可变快照，切换分辨率不会改变正在读取的坐标。
    internal static ReadOnlySpan<ArrowSpan> GetArrowRows(int w, int h)
    {
        var cached = Volatile.Read(ref _arrowPlan);
        if (cached != null && cached.Width == w && cached.Height == h) return cached.Rows;

        double scale = w / 1920.0;
        var rows = new List<ArrowSpan>();
        for (int y = 0; y < h; y++)
        {
            double dy = y - h * 0.5;
            int start = -1;
            for (int x = 0; x < w;)
            {
                double dx = x - w * 0.5;
                double d = Math.Sqrt(dx * dx + dy * dy);
                double margin = Math.Abs(d - RingR(Math.Atan2(dy, dx), scale)) - 50 * scale;
                if (margin <= 0)
                {
                    if (start < 0) start = x;
                }
                else if (start >= 0)
                {
                    rows.Add(new ArrowSpan(y, start, x));
                    start = -1;
                }

                // 系数绝对值求和可得环带内径 > 300*scale，|RingR'| < 140*scale。
                // 半径 ≥ 150*scale 时每横移 1px 边距变化 < 2px，只跨过确定同侧的点。
                double safe = d < 150 * scale ? 300 * scale - d :
                    Math.Min(d - 150 * scale, Math.Abs(margin) / 2);
                x += Math.Max(1, (int)safe);
            }
            if (start >= 0) rows.Add(new ArrowSpan(y, start, w));
        }
        var plan = new ArrowPlan(w, h, rows.ToArray());
        Volatile.Write(ref _arrowPlan, plan);
        return plan.Rows;
    }

    // 血条像素不参与箭头颜色匹配，但要参与遮挡判定。
    private static unsafe bool IsArrowHp(byte* p) =>
        p[2] >= 250 && Math.Abs(p[1] - 90) <= 5 && Math.Abs(p[0] - 90) <= 5;

    /// <summary>
    /// 红色箭头核心识别算法（见 <see cref="FindRedArrowAngles"/> 说明）。
    /// </summary>
    internal static List<double> AnalyzeRedArrows(Mat src, List<Rect>? arrowRects = null)
    {
        if (src.Empty()) return new();
        int w = src.Width, h = src.Height;
        double scale = w / 1920.0;
        double cx = w * 0.5, cy = h * 0.5;
        var cls = ArrayPool<byte>.Shared.Rent(checked(w * h));
        List<RedArrowComp> comps;
        try
        {
            comps = FindArrowComponents(src, cls);
        }
        finally
        {
            GC.KeepAlive(src);
            ArrayPool<byte>.Shared.Return(cls);
        }
        if (comps.Count == 0) return new();

        // 每域统计：内外端点、质心角、腰宽
        foreach (var c in comps)
        {
            double sx = 0, sy = 0;
            var ds = new List<double>(c.Pix.Count);
            var phis = new List<double>(c.Pix.Count);
            foreach (var p in c.Pix)
            {
                int px = p % w, py = p / w;
                double dx = px - cx, dy = py - cy;
                double d = Math.Sqrt(dx * dx + dy * dy);
                ds.Add(d);
                phis.Add(Math.Atan2(dy, dx));
                if (d < c.MinD) c.MinD = d;
                if (d > c.MaxD) c.MaxD = d;
                sx += px;
                sy += py;
                if (px < c.MinX) c.MinX = px;
                if (px > c.MaxX) c.MaxX = px;
                if (py < c.MinY) c.MinY = py;
                if (py > c.MaxY) c.MaxY = py;
            }
            c.Phi = Math.Atan2(sy / c.Pix.Count - cy, sx / c.Pix.Count - cx);
            c.Ring = RingR(c.Phi, scale);

            // 腰宽 MaxW：按径向距离 2px 分箱，箱内角度跨度 × 该箱半径 的最大值
            var bMin = new Dictionary<int, double>();
            var bMax = new Dictionary<int, double>();
            var bCent = new Dictionary<int, double>();
            for (int i = 0; i < ds.Count; i++)
            {
                double dphi = phis[i] - c.Phi;
                while (dphi > Math.PI) dphi -= 2 * Math.PI;
                while (dphi < -Math.PI) dphi += 2 * Math.PI;
                int bin = (int)(ds[i] / 2);
                if (!bMin.TryGetValue(bin, out _))
                {
                    bMin[bin] = dphi;
                    bMax[bin] = dphi;
                    bCent[bin] = ds[i];
                }
                else
                {
                    if (dphi < bMin[bin]) bMin[bin] = dphi;
                    if (dphi > bMax[bin]) bMax[bin] = dphi;
                }
            }
            foreach (var kv in bMin)
            {
                double bw = (bMax[kv.Key] - bMin[kv.Key]) * bCent[kv.Key];
                if (bw > c.MaxW) c.MaxW = bw;
            }

            c.HasInner = c.MinD >= c.Ring - 18 * scale && c.MinD <= c.Ring - 4 * scale && c.MaxW >= 18 * scale;
            c.HasOuter = c.MaxD >= c.Ring + 6 * scale && c.MaxD <= c.Ring + 20 * scale && c.MaxW >= 18 * scale;
        }

        // 箭头组合：both / 配对 / 血条遮挡分支
        var both = new List<RedArrowComp>();
        var innerOnly = new List<RedArrowComp>();
        var outerOnly = new List<RedArrowComp>();
        foreach (var c in comps)
        {
            if (c.HasInner && c.HasOuter) both.Add(c);
            else if (c.HasInner) innerOnly.Add(c);
            else if (c.HasOuter) outerOnly.Add(c);
        }

        var arrows = new List<(RedArrowComp? Inner, RedArrowComp? Outer)>();
        foreach (var c in both) arrows.Add((c, c));

        var usedI = new bool[innerOnly.Count];
        var usedO = new bool[outerOnly.Count];
        for (int i = 0; i < innerOnly.Count; i++)
        {
            if (usedI[i]) continue;
            for (int j = 0; j < outerOnly.Count; j++)
            {
                if (usedO[j]) continue;
                if (Math.Abs(AngleDiff(innerOnly[i].Phi, outerOnly[j].Phi)) <= 0.105)
                {
                    arrows.Add((innerOnly[i], outerOnly[j]));
                    usedI[i] = true;
                    usedO[j] = true;
                    break;
                }
            }
        }
        for (int i = 0; i < innerOnly.Count; i++)
        {
            if (usedI[i]) continue;
            if (HasHpInBand(src, cx, cy, innerOnly[i], innerOnly[i].Ring + 2 * scale, innerOnly[i].Ring + 50 * scale))
                arrows.Add((innerOnly[i], null));
        }
        for (int j = 0; j < outerOnly.Count; j++)
        {
            if (usedO[j]) continue;
            if (HasHpInBand(src, cx, cy, outerOnly[j], outerOnly[j].Ring - 50 * scale, outerOnly[j].Ring - 2 * scale))
                arrows.Add((null, outerOnly[j]));
        }

        // 产出：角度（质心角）+ 可选外接矩形（内外尖部件合并）
        var result = new List<double>(arrows.Count);
        foreach (var a in arrows)
        {
            var comp = a.Inner ?? a.Outer!;
            result.Add(comp.Phi * 180.0 / Math.PI);
            arrowRects?.Add(new Rect(
                Math.Min(a.Inner?.MinX ?? int.MaxValue, a.Outer?.MinX ?? int.MaxValue),
                Math.Min(a.Inner?.MinY ?? int.MaxValue, a.Outer?.MinY ?? int.MaxValue),
                Math.Max(a.Inner?.MaxX ?? int.MinValue, a.Outer?.MaxX ?? int.MinValue) - Math.Min(a.Inner?.MinX ?? int.MaxValue, a.Outer?.MinX ?? int.MaxValue) + 1,
                Math.Max(a.Inner?.MaxY ?? int.MinValue, a.Outer?.MaxY ?? int.MinValue) - Math.Min(a.Inner?.MinY ?? int.MaxValue, a.Outer?.MinY ?? int.MaxValue) + 1));
        }
        return result;
    }

    // 先按扫描线提取候选点，再对候选范围做闭运算和连通域遍历。
    private static unsafe List<RedArrowComp> FindArrowComponents(Mat src, byte[] cls)
    {
        int w = src.Width, h = src.Height, channels = src.Channels();
        if (src.Depth() != MatType.CV_8U || channels < 3) return new();
        var rows = GetArrowRows(w, h);
        Array.Clear(cls, 0, w * h);
        int left = w, top = h, right = -1, bottom = -1;
        foreach (var span in rows)
        {
            byte* row = (byte*)src.Ptr(span.Y);
            for (int x = span.Start; x < span.End; x++)
            {
                byte* p = row + x * channels;
                byte b = p[0], g = p[1], r = p[2];
                if (r > 240 && g >= 40 && g <= 115 && b >= 70 && b <= 138
                    && (b - g) >= -15 && (r - g) >= 110 && (r - b) >= 110 && !IsArrowHp(p))
                {
                    cls[span.Y * w + x] = 1;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, span.Y);
                    bottom = span.Y;
                }
            }
        }
        if (right < 0) return new();

        // 3×3 闭运算的输出只依赖两像素邻域。值为 1 的输出必在候选两像素内，
        // 再向外保留两像素血条（值为 2），包括傅里叶环带外的血条。
        left = Math.Max(0, left - 4);
        top = Math.Max(0, top - 4);
        right = Math.Min(w - 1, right + 4);
        bottom = Math.Min(h - 1, bottom + 4);
        for (int y = top; y <= bottom; y++)
        {
            byte* row = (byte*)src.Ptr(y);
            for (int x = left; x <= right; x++)
                if (IsArrowHp(row + x * channels)) cls[y * w + x] = 2;
        }
        using var full = Mat.FromPixelData(h, w, MatType.CV_8UC1, cls);
        using var mask = new Mat(full, new Rect(left, top, right - left + 1, bottom - top + 1));
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);

        // 沿用原来的行序和深度优先顺序，腰宽分箱使用每箱首次访问的像素半径。
        var stack = new Stack<int>();
        var comps = new List<RedArrowComp>();
        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            int idx = y * w + x;
            if (cls[idx] != 1) continue;
            var c = new RedArrowComp();
            stack.Push(idx);
            while (stack.Count > 0)
            {
                int p = stack.Pop();
                if (cls[p] != 1) continue;
                cls[p] = 0;
                c.Pix.Add(p);
                int px = p % w, py = p / w;
                for (int ny = Math.Max(top, py - 1); ny <= Math.Min(bottom, py + 1); ny++)
                for (int nx = Math.Max(left, px - 1); nx <= Math.Min(right, px + 1); nx++)
                    if (cls[ny * w + nx] == 1) stack.Push(ny * w + nx);
            }
            if (c.Pix.Count >= 10) comps.Add(c);
        }
        return comps;
    }

    /// <summary>
    /// 判断血条像素是否覆盖指定连通域方向上的 [dMin, dMax] 环带（±0.07 rad 角度窗内血条像素 ≥5）。
    /// 用于遮挡分支：被血条遮挡一侧尖的箭头，另一侧尖 + 血条覆盖即判为箭头。
    /// </summary>
    private static unsafe bool HasHpInBand(Mat src, double cx, double cy, RedArrowComp c, double dMin, double dMax)
    {
        // 直接读原图。角窗内到中心射线中点的距离不超过半径区间半宽加最大弧长。
        double mid = (dMin + dMax) / 2;
        double radius = (dMax - dMin) / 2 + dMax * 0.07;
        double mx = cx + mid * Math.Cos(c.Phi), my = cy + mid * Math.Sin(c.Phi);
        int left = Math.Max(0, (int)Math.Floor(mx - radius));
        int right = Math.Min(src.Width - 1, (int)Math.Ceiling(mx + radius));
        int top = Math.Max(0, (int)Math.Floor(my - radius));
        int bottom = Math.Min(src.Height - 1, (int)Math.Ceiling(my + radius));
        int cnt = 0, channels = src.Channels();
        for (int y = top; y <= bottom; y++)
        {
            byte* row = (byte*)src.Ptr(y);
            for (int x = left; x <= right; x++)
            {
                if (!IsArrowHp(row + x * channels)) continue;
                double dx = x - cx, dy = y - cy;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < dMin || d > dMax) continue;
                if (Math.Abs(AngleDiff(Math.Atan2(dy, dx), c.Phi)) <= 0.07 && ++cnt >= 5)
                {
                    GC.KeepAlive(src);
                    return true;
                }
            }
        }
        GC.KeepAlive(src);
        return false;
    }

    /// <summary>
    /// 角度差归一化到 [-π, π]
    /// </summary>
    private static double AngleDiff(double a, double b)
    {
        double d = a - b;
        while (d > Math.PI) d -= 2 * Math.PI;
        while (d < -Math.PI) d += 2 * Math.PI;
        return d;
    }
}
