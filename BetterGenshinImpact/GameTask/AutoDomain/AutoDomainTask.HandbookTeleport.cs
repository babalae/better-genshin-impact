using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoDomain;

// 通过冒险之证「秘境」页的定位按钮跳转大地图并传送，失败时由 TpDomain 改用大地图坐标传送。
// 流程：F1 打开冒险之证 → 秘境页签 → 秘境分类 → 秘境名称所在行的定位按钮 → 大地图传送面板确认传送。
public partial class AutoDomainTask
{
    // 以下比例以 1920×1080 的冒险之证界面为基准，OCR 区域四周留有余量。

    /// <summary>左侧页签列（见闻/委托/秘境/讨伐……）的 OCR 区域，相对画面的比例。</summary>
    private const double HandbookTabLeft = .03, HandbookTabTop = .15, HandbookTabWidth = .16, HandbookTabHeight = .70;

    /// <summary>第二列秘境分类（提升指南、圣遗物、武器突破素材、天赋突破素材……）的 OCR 区域，相对画面的比例。</summary>
    private const double HandbookCategoryLeft = .18, HandbookCategoryTop = .25, HandbookCategoryWidth = .20, HandbookCategoryHeight = .35;

    /// <summary>右侧秘境列表名称列的 OCR 区域，相对画面的比例；右边界止于「概率掉落」文字之前。</summary>
    private const double HandbookListLeft = .385, HandbookListTop = .22, HandbookListWidth = .19, HandbookListHeight = .66;

    /// <summary>名称行完整可见的下边界，相对画面高度；避免点击被列表底部裁切的行。</summary>
    private const double HandbookListVisibleBottom = .84;

    // 每行最右侧的定位按钮，位置以「行距」为单位相对秘境名称计算，不依赖整个画面的比例。

    /// <summary>定位按钮中心在名称左边缘右侧的距离，单位为行距。</summary>
    private const double HandbookPinOffsetXInRows = 5.35;

    /// <summary>定位按钮中心在名称文字中心下方的距离，单位为行距。</summary>
    private const double HandbookPinOffsetYInRows = .11;

    /// <summary>定位按钮所在竖条的左右边界（相对名称左边缘，单位为行距）。按钮左侧的奖励图标也有棕色，不能纳入搜索。</summary>
    private const double HandbookPinStripLeftInRows = 5.15, HandbookPinStripRightInRows = 5.55;

    /// <summary>在推算位置上下搜索定位按钮的半高，单位为行距。</summary>
    private const double HandbookPinSearchHalfHeightInRows = .3;

    /// <summary>定位按钮棕色（RGB 约 140,108,80）的下限，BGR。竖条底色与卡片底色都不在此范围内。</summary>
    private static readonly Scalar HandbookPinColorLow = new(40, 70, 100);

    /// <summary>定位按钮棕色的上限，BGR。</summary>
    private static readonly Scalar HandbookPinColorHigh = new(115, 140, 180);

    /// <summary>滚动秘境列表时鼠标停留位置的横坐标（1080P，名称列空白处）。</summary>
    private const int HandbookListScrollX = 1000;

    /// <summary>滚动秘境列表时鼠标停留位置的纵坐标（1080P）。</summary>
    private const int HandbookListScrollY = 620;

    /// <summary>估算不出行距时使用的默认行距，相对画面高度（1080P 下约 144 像素）。</summary>
    private const double HandbookDefaultRowSpacing = .133;

    /// <summary>实测行距与默认行距允许的相对偏差，超出时视为不可靠。</summary>
    private const double HandbookRowSpacingTolerance = .2;

    /// <summary>滚回列表顶部时每轮向上滚动的格数。</summary>
    private const int HandbookScrollToTopNotches = 20;

    /// <summary>滚回列表顶部最多的轮数。</summary>
    private const int HandbookMaxScrollToTopRounds = 10;

    /// <summary>
    /// 向下查找时第一页的滚动格数；之后按实测的每格位移调整每页格数。
    /// 1080P 实测每格约 18 像素，10 格约 1.3 行，各分辨率下都不会漏行。
    /// </summary>
    private const int HandbookInitialScrollNotches = 10;

    /// <summary>向下查找时每页最多的滚动格数；1080P 下按重叠计算约为 25 格。</summary>
    private const int HandbookMaxScrollNotches = 30;

    /// <summary>
    /// 每页向下滚动后与上一页保留的重叠高度，单位为行距。上一页底部未完整显示的行滚动后一定完整可见，
    /// 不会漏行；重叠的秘境行也用来测量实际位移。
    /// </summary>
    private const double HandbookScrollOverlapRows = 1.5;

    /// <summary>每格滚轮之间的间隔（毫秒）。游戏 30 fps 时一帧约 33 毫秒，过快会丢失滚动。</summary>
    private const int HandbookScrollNotchIntervalMs = 40;

    /// <summary>滚动后等待列表动画结束、截图源刷新的时间（毫秒）。</summary>
    private const int HandbookScrollSettleMs = 500;

    /// <summary>位移小于该值（单位为行距）视为滚动后列表没有移动。</summary>
    private const double HandbookUnchangedMaxMoveRows = .1;

    /// <summary>确认到底所需的连续「滚动后列表没有移动」次数，避免偶发丢失一次滚动就误判到底。</summary>
    private const int HandbookBottomConfirmRounds = 2;

    /// <summary>秘境列表最多读取的次数（含滚回顶部与确认读取），防止界面异常时无限滚动。</summary>
    private const int HandbookMaxListReads = 50;

    /// <summary>找到目标行后再次截图确认位置前的等待时间（毫秒）；列表仍在滚动时两次位置不同，不点击。</summary>
    private const int HandbookMatchConfirmDelayMs = 200;

    /// <summary>
    /// 已收录秘境（tp.json 中的秘境类传送点）的规范化名称，用于识别列表中的秘境名称行并估算行距。
    /// </summary>
    private static readonly Lazy<HashSet<string>> HandbookKnownDomainNames = new(() =>
        MapLazyAssets.Get().ScenesDic.Values
            .SelectMany(scene => scene.Points)
            .Where(point => point.Type is "BlessDomain" or "ForgeryDomain" or "MasteryDomain" or "TrounceDomain")
            .Select(point => point.Name)
            .OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(NormalizeGuideDomainName)
            .ToHashSet());

    /// <summary>
    /// 通过冒险之证传送到秘境门口。成功返回 true；任何一步失败都会回到主界面并返回 false，
    /// 由调用方决定是否改用大地图坐标传送。
    /// </summary>
    /// <param name="domainName">秘境名称；自定义秘境为用户填写的完整名称。</param>
    /// <param name="domainType">秘境类型（BlessDomain / ForgeryDomain / MasteryDomain），决定点击哪个分类。</param>
    /// <param name="targetTp">已收录秘境的传送点，用于在大地图候选列表中挑选匹配项；自定义秘境为 null。</param>
    /// <param name="isCustomDomain">是否为自定义秘境：名称必须完全一致才算匹配，避免命中名称相近的其他秘境。</param>
    /// <returns>是否已传送到秘境门口。</returns>
    private async Task<bool> TryTpDomainByHandbook(string domainName, string? domainType, GiTpPosition? targetTp,
        bool isCustomDomain = false)
    {
        var gameLanguage = _allConfig.OtherConfig.GameCultureInfoName;
        if (!IsHandbookTeleportSupported())
        {
            Logger.LogDebug("自动秘境：冒险之证传送目前只支持简体中文游戏，当前游戏语言为 {Language}", gameLanguage);
            return false;
        }

        var categoryKey = domainType switch
        {
            CustomDomainTypes.Blessing => GameTextKeys.Domain.HandbookBlessing,
            CustomDomainTypes.Forgery => GameTextKeys.Domain.HandbookForgery,
            CustomDomainTypes.Mastery => GameTextKeys.Domain.HandbookMastery,
            _ => null
        };
        if (categoryKey == null)
        {
            Logger.LogDebug("自动秘境：{Domain} 的类型 {Type} 不在冒险之证秘境分类中", domainName, domainType);
            return false;
        }

        try
        {
            // 1. 回到主界面后打开冒险之证
            await new ReturnMainUiTask(_runtime).Start(_ct);
            await _runtime.Delay(300, _ct);
            InputHub.Foreground.SimulateAction(GIActions.OpenAdventurerHandbook);
            // 开书动画结束前的截图识别不到页签
            await _runtime.Delay(1500, _ct);

            // 2. 切换到秘境页签与对应分类
            var tabText = GameTextService.Instance.Get(GameTextKeys.Domain.HandbookTab, gameLanguage);
            if (!await ClickHandbookText(text => text == tabText,
                    HandbookTabLeft, HandbookTabTop, HandbookTabWidth, HandbookTabHeight))
            {
                throw new InvalidOperationException($"未找到「{tabText}」页签");
            }

            var categoryText = GameTextService.Instance.Get(categoryKey, gameLanguage);
            if (!await ClickHandbookText(text => text.Contains(categoryText, StringComparison.Ordinal),
                    HandbookCategoryLeft, HandbookCategoryTop, HandbookCategoryWidth, HandbookCategoryHeight))
            {
                throw new InvalidOperationException($"未找到「{categoryText}」分类");
            }

            // 3. 在秘境列表中找到目标并点击定位按钮（查找到列表底部仍未找到时抛出异常），等待跳转大地图
            await ClickHandbookDomainPin(domainName, exactMatch: isCustomDomain);

            if (!await WaitForBigMapFromHandbook())
            {
                throw new InvalidOperationException("点击定位按钮后未打开大地图");
            }

            // 4. 跳转后的大地图已选中秘境，确认传送面板并等待传送完成
            var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _allConfig, _ct);
            if (!await tpTask.ConfirmTeleportInOpenedBigMap(targetTp))
            {
                // 传送面板未自动弹出时，跳转后的地图以秘境为中心，点击中心一次再确认
                Logger.LogDebug("自动秘境：跳转大地图后未出现传送面板，点击地图中心重试");
                _runtime.GameRegion1080PPosClick(960, 540);
                if (!await tpTask.ConfirmTeleportInOpenedBigMap(targetTp))
                {
                    throw new InvalidOperationException("大地图未出现秘境传送面板");
                }
            }

            Logger.LogInformation("自动秘境：已通过冒险之证传送到 {Domain}", domainName);
            return true;
        }
        catch (Exception e) when (e is not (OperationCanceledException or NormalEndException))
        {
            Logger.LogDebug(e, "自动秘境：通过冒险之证传送失败");
            Logger.LogWarning("自动秘境：通过冒险之证传送失败（{Reason}），{Next}", e.Message,
                targetTp != null ? "改用大地图传送" : "自定义秘境没有地图坐标，无法改用大地图传送");
            try
            {
                await new ReturnMainUiTask(_runtime).Start(_ct);
            }
            catch (Exception returnError) when (returnError is not (OperationCanceledException or NormalEndException))
            {
                Logger.LogDebug(returnError, "自动秘境：冒险之证传送失败后返回主界面失败");
            }

            return false;
        }
    }

    /// <summary>
    /// 冒险之证传送是否适用于当前游戏语言：已收录秘境的名称来自 tp.json（简体中文），页签与分类文本目前也只有简体中文。
    /// </summary>
    /// <returns>游戏语言为简体中文时返回 true。</returns>
    private bool IsHandbookTeleportSupported()
    {
        // 按配置的语言判断，不用 GetEffectiveLanguage：语言插件停用时它会回退为简体中文，但游戏客户端仍是原语言
        var gameLanguage = _allConfig.OtherConfig.GameCultureInfoName;
        if (string.IsNullOrEmpty(gameLanguage))
        {
            // 未配置时按基准语言处理
            return true;
        }

        try
        {
            // 沿父区域查找，兼容 zh-CN 等简体中文别名
            for (var culture = CultureInfo.GetCultureInfo(gameLanguage); !string.IsNullOrEmpty(culture.Name); culture = culture.Parent)
            {
                if (string.Equals(culture.Name, GameTextService.BaseLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (CultureNotFoundException)
        {
            // 无法识别的语言名不能确认是简体中文，按不支持处理
        }

        return false;
    }

    /// <summary>
    /// 在指定区域内 OCR，点击第一个满足条件的文字（比较前去除空白）。
    /// </summary>
    /// <param name="predicate">判断去除空白后的 OCR 文字是否为目标。</param>
    /// <param name="x">区域左边界，相对画面宽度的比例。</param>
    /// <param name="y">区域上边界，相对画面高度的比例。</param>
    /// <param name="w">区域宽度，相对画面宽度的比例。</param>
    /// <param name="h">区域高度，相对画面高度的比例。</param>
    /// <returns>是否找到并点击。</returns>
    private async Task<bool> ClickHandbookText(Func<string, bool> predicate, double x, double y, double w, double h)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            _ct.ThrowIfCancellationRequested();
            using var screen = _runtime.CaptureToRectArea();
            var texts = screen.FindMulti(RecognitionObject.Ocr(
                screen.Width * x, screen.Height * y, screen.Width * w, screen.Height * h));
            try
            {
                var match = texts.FirstOrDefault(r => predicate(Regex.Replace(r.Text, @"\s+", "")));
                if (match != null)
                {
                    match.Click();
                    // 切换页签或分类后列表重新加载
                    await _runtime.Delay(800, _ct);
                    return true;
                }
            }
            finally
            {
                foreach (var text in texts) text.Dispose();
            }

            await _runtime.Delay(300, _ct);
        }

        return false;
    }

    /// <summary>
    /// 在秘境列表中找到目标秘境，点击该行的定位按钮。
    /// 先检查当前画面，再滚回顶部，然后向下逐页查找：每页滚动的格数按实测位移调整，尽量快且保证不漏行；
    /// 连续确认列表不再移动才视为到底。找到目标后不滚动再读一次，两次位置一致（列表已停稳）才点击。
    /// </summary>
    /// <param name="domainName">秘境名称。</param>
    /// <param name="exactMatch">为 true 时名称必须完全一致才算匹配，避免自定义秘境命中名称相近的其他秘境。</param>
    /// <exception cref="InvalidOperationException">查找到列表底部仍未找到，或列表一直没有到底。</exception>
    private async Task ClickHandbookDomainPin(string domainName, bool exactMatch)
    {
        var target = NormalizeGuideDomainName(domainName);
        _runtime.GameRegion1080PPosMove(HandbookListScrollX, HandbookListScrollY);
        await _runtime.Delay(100, _ct);

        // 列表可能保留上次的滚动位置：先滚回顶部（滚动后内容不再变化），再向下查找
        var scrollingUp = true;
        var upRounds = 0;
        var notches = HandbookInitialScrollNotches;
        var lastNotches = notches;
        var unchangedRounds = 0;
        // 上一次读取时目标行的中心纵坐标；列表可能还在滚动，连续两次位置一致才点击
        double? pendingMatchY = null;
        HandbookListPage? previous = null;
        for (var read = 1; read <= HandbookMaxListReads; read++)
        {
            _ct.ThrowIfCancellationRequested();
            var rereadWithoutScroll = false;
            HandbookListPage current;
            double? moved;
            bool unchanged;
            int captureHeight;
            using (var capture = _runtime.CaptureToRectArea())
            {
                captureHeight = capture.Height;
                var rows = capture.FindMulti(RecognitionObject.Ocr(
                    capture.Width * HandbookListLeft, capture.Height * HandbookListTop,
                    capture.Width * HandbookListWidth, capture.Height * HandbookListHeight));
                try
                {
                    current = ReadHandbookListPage(rows, capture.Height);
                    moved = previous == null ? null : MeasureHandbookListMove(previous, current);
                    unchanged = previous != null && IsHandbookListUnchanged(previous, current, moved);
                    unchangedRounds = unchanged ? unchangedRounds + 1 : 0;

                    // 名称行完整可见才点击；向下滚动后列表不动说明已到底，底部被裁切的行不会再往上移，也接受
                    var atBottom = !scrollingUp && unchanged;
                    var candidates = rows
                        .Where(r => exactMatch
                            ? NormalizeGuideDomainName(r.Text) == target
                            : NormalizeGuideDomainName(r.Text).Contains(target, StringComparison.Ordinal))
                        .Select(r => new Rect(r.X, r.Y, r.Width, r.Height))
                        .ToList();
                    var visibleIndex = candidates.FindIndex(r => r.Bottom <= capture.Height * HandbookListVisibleBottom);
                    Rect? match = visibleIndex >= 0 ? candidates[visibleIndex]
                        : atBottom && candidates.Count > 0 ? candidates[0]
                        : null;
                    if (match is { } nameRect)
                    {
                        var matchY = nameRect.Y + nameRect.Height / 2d;
                        if (pendingMatchY is { } lastMatchY
                            && Math.Abs(matchY - lastMatchY) < current.RowSpacing * HandbookUnchangedMaxMoveRows)
                        {
                            var (pinX, pinY, refined) = LocateHandbookPin(capture, nameRect, current.RowSpacing);
                            Logger.LogDebug("自动秘境：冒险之证第 {Read} 次读取秘境列表找到 {Domain}，行距 {Spacing:F0}，点击定位按钮 ({X:F0},{Y:F0})，{Source}",
                                read, domainName, current.RowSpacing, pinX, pinY, refined ? "按图标颜色校正" : "按行距推算");
                            capture.ClickTo(pinX, pinY);
                            return;
                        }

                        // 第一次找到或位置变了：列表可能还在滚动，不滚动再读一次确认
                        pendingMatchY = matchY;
                        rereadWithoutScroll = true;
                    }
                    else if (pendingMatchY != null)
                    {
                        // 上次找到、这次没找到：可能是识别抖动，不滚动再读一次，避免滚过目标
                        pendingMatchY = null;
                        rereadWithoutScroll = true;
                    }
                }
                finally
                {
                    foreach (var row in rows) row.Dispose();
                }
            }

            if (rereadWithoutScroll)
            {
                await _runtime.Delay(HandbookMatchConfirmDelayMs, _ct);
                continue;
            }

            if (scrollingUp)
            {
                if (!unchanged && upRounds < HandbookMaxScrollToTopRounds)
                {
                    previous = current;
                    upRounds++;
                    await ScrollHandbookList(HandbookScrollToTopNotches);
                    continue;
                }

                // 已在顶部，开始向下查找
                scrollingUp = false;
                unchangedRounds = 0;
            }
            else if (unchanged)
            {
                if (unchangedRounds >= HandbookBottomConfirmRounds)
                {
                    throw new InvalidOperationException($"已查找到秘境列表底部，未找到 {domainName}");
                }
            }
            else if (moved is { } distance && distance > 0)
            {
                // 按实测的每格位移决定下一页滚动格数：尽量多滚，但与上一页保留重叠，保证不漏行
                var perNotch = distance / lastNotches;
                var travel = (HandbookListVisibleBottom - HandbookListTop) * captureHeight
                             - HandbookScrollOverlapRows * current.RowSpacing;
                notches = Math.Clamp((int)Math.Floor(travel / perNotch), 1, HandbookMaxScrollNotches);
                Logger.LogDebug("自动秘境：冒险之证秘境列表每格滚动 {PerNotch:F0} 像素，下一页滚动 {Notches} 格", perNotch, notches);
            }
            else if (moved == null && previous is { DomainRows.Count: > 0 } && current.DomainRows.Count > 0)
            {
                // 上下两页没有共同的秘境行：可能滚过头漏了行，退回上一页附近并减少每页格数
                Logger.LogDebug("自动秘境：冒险之证秘境列表滚动 {Notches} 格后与上一页没有重叠，退回重新查找", lastNotches);
                notches = Math.Max(1, lastNotches / 2);
                previous = null;
                await ScrollHandbookList(lastNotches);
                continue;
            }

            previous = current;
            lastNotches = notches;
            await ScrollHandbookList(-notches);
        }

        throw new InvalidOperationException($"秘境列表读取 {HandbookMaxListReads} 次仍未到底，未找到 {domainName}");
    }

    /// <summary>
    /// 秘境列表一页的 OCR 摘要。
    /// </summary>
    /// <param name="Signature">按纵坐标排列的全部文字，测不出位移时用来判断内容是否变化。</param>
    /// <param name="DomainRows">可识别的秘境名称（规范化）到名称中心纵坐标的映射，用来测量滚动位移。</param>
    /// <param name="RowSpacing">行距（像素）；无法从秘境名称估算时为默认行距。</param>
    private sealed record HandbookListPage(string Signature, IReadOnlyDictionary<string, double> DomainRows, double RowSpacing);

    /// <summary>
    /// 汇总秘境列表一页的 OCR 结果。
    /// </summary>
    /// <param name="rows">秘境列表名称列的 OCR 结果。</param>
    /// <param name="captureHeight">截图高度。</param>
    /// <returns>该页的摘要。</returns>
    private HandbookListPage ReadHandbookListPage(IReadOnlyCollection<Region> rows, int captureHeight)
    {
        var texts = rows
            .Select(r => (Text: NormalizeGuideDomainName(r.Text), CenterY: r.Y + r.Height / 2d))
            .Where(t => t.Text.Length > 0)
            .OrderBy(t => t.CenterY)
            .ToList();
        // 同名的行无法对应，不参与位移测量
        var domainRows = texts
            .Where(t => IsHandbookDomainRow(t.Text))
            .GroupBy(t => t.Text)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().CenterY);
        var rowSpacing = EstimateHandbookRowSpacing(rows, captureHeight) ?? captureHeight * HandbookDefaultRowSpacing;
        return new HandbookListPage(string.Join("|", texts.Select(t => t.Text)), domainRows, rowSpacing);
    }

    /// <summary>
    /// 用两页都出现的秘境名称测量列表滚动的距离，取中位数。
    /// </summary>
    /// <param name="previous">滚动前的一页。</param>
    /// <param name="current">滚动后的一页。</param>
    /// <returns>列表内容向上移动的像素（向下滚动为正）；两页没有共同的秘境名称时为 null。</returns>
    private static double? MeasureHandbookListMove(HandbookListPage previous, HandbookListPage current)
    {
        var moves = previous.DomainRows
            .Where(row => current.DomainRows.ContainsKey(row.Key))
            .Select(row => row.Value - current.DomainRows[row.Key])
            .Order()
            .ToList();
        return moves.Count == 0 ? null : moves[moves.Count / 2];
    }

    /// <summary>
    /// 滚动后列表是否没有移动：测得出位移时按位移判断，否则比较全部文字。
    /// </summary>
    /// <param name="previous">滚动前的一页。</param>
    /// <param name="current">滚动后的一页。</param>
    /// <param name="moved">测得的位移（像素），测不出时为 null。</param>
    /// <returns>列表没有移动时返回 true。</returns>
    private static bool IsHandbookListUnchanged(HandbookListPage previous, HandbookListPage current, double? moved)
    {
        return moved is { } distance
            ? Math.Abs(distance) < current.RowSpacing * HandbookUnchangedMaxMoveRows
            : current.Signature == previous.Signature;
    }

    /// <summary>
    /// 在秘境列表上滚动鼠标滚轮，并等待列表停稳。
    /// </summary>
    /// <param name="notches">滚动格数：正数向上，负数向下。</param>
    private async Task ScrollHandbookList(int notches)
    {
        _runtime.GameRegion1080PPosMove(HandbookListScrollX, HandbookListScrollY);
        for (var i = 0; i < Math.Abs(notches); i++)
        {
            InputHub.Foreground.Mouse.VerticalScroll(Math.Sign(notches));
            await _runtime.Delay(HandbookScrollNotchIntervalMs, _ct);
        }

        // 等待列表滚动动画结束、截图源刷新
        await _runtime.Delay(HandbookScrollSettleMs, _ct);
    }

    /// <summary>
    /// 是否为秘境名称行：已收录的秘境名称，或自定义秘境名称（新秘境尚未收录）。
    /// </summary>
    /// <param name="normalizedText">规范化后的 OCR 文字。</param>
    /// <returns>是秘境名称行时返回 true。</returns>
    private bool IsHandbookDomainRow(string normalizedText)
    {
        return HandbookKnownDomainNames.Value.Contains(normalizedText)
               || _customDomains.Any(entry => NormalizeGuideDomainName(entry.Name) == normalizedText);
    }

    /// <summary>
    /// 用相邻两行秘境名称的纵向距离估算行距。名称之间若夹着未收录或漏识别的秘境，差值会是行距的整数倍，
    /// 先按默认行距折算为单行，再舍弃与默认行距相差过大的结果，取最小值。
    /// </summary>
    /// <param name="rows">秘境列表名称列的 OCR 结果。</param>
    /// <param name="captureHeight">截图高度。</param>
    /// <returns>行距（像素）；可识别的秘境名称不足两行，或无法确定单行行距时为 null。</returns>
    private double? EstimateHandbookRowSpacing(IEnumerable<Region> rows, int captureHeight)
    {
        var centers = rows
            .Where(r => IsHandbookDomainRow(NormalizeGuideDomainName(r.Text)))
            .Select(r => r.Y + r.Height / 2d)
            .OrderBy(y => y)
            .ToList();
        // 秘境任务只支持 16:9，默认行距在各分辨率下都成立，可用来判断差值跨了几行
        var defaultSpacing = captureHeight * HandbookDefaultRowSpacing;
        var spacings = centers.Zip(centers.Skip(1), (a, b) => b - a)
            .Select(d => d / Math.Max(1, Math.Round(d / defaultSpacing)))
            .Where(d => Math.Abs(d - defaultSpacing) <= defaultSpacing * HandbookRowSpacingTolerance)
            .ToList();
        return spacings.Count == 0 ? null : spacings.Min();
    }

    /// <summary>
    /// 先按行距推算定位按钮中心，再在按钮所在竖条内找棕色图标像素的中心校正；找不到时使用推算位置。
    /// </summary>
    /// <param name="capture">当前截图。</param>
    /// <param name="nameRect">目标秘境名称所占区域。</param>
    /// <param name="rowSpacing">秘境列表行距（像素）。</param>
    /// <returns>定位按钮中心坐标，以及是否经过颜色校正。</returns>
    private static (double X, double Y, bool Refined) LocateHandbookPin(ImageRegion capture, Rect nameRect, double rowSpacing)
    {
        var predictedX = nameRect.X + rowSpacing * HandbookPinOffsetXInRows;
        var predictedY = nameRect.Y + nameRect.Height / 2d + rowSpacing * HandbookPinOffsetYInRows;

        var left = (int)Math.Round(nameRect.X + rowSpacing * HandbookPinStripLeftInRows);
        var right = (int)Math.Round(nameRect.X + rowSpacing * HandbookPinStripRightInRows);
        var top = (int)Math.Round(predictedY - rowSpacing * HandbookPinSearchHalfHeightInRows);
        var bottom = (int)Math.Round(predictedY + rowSpacing * HandbookPinSearchHalfHeightInRows);
        var searchRect = new Rect(left, top, right - left, bottom - top)
            .Intersect(new Rect(0, 0, capture.Width, capture.Height));
        if (searchRect.Width <= 0 || searchRect.Height <= 0)
        {
            return (Math.Min(predictedX, capture.Width - 1), predictedY, false);
        }

        using var roi = new Mat(capture.SrcMat, searchRect);
        using var bgr = new Mat();
        if (roi.Channels() == 4) Cv2.CvtColor(roi, bgr, ColorConversionCodes.BGRA2BGR);
        else roi.CopyTo(bgr);
        using var mask = new Mat();
        Cv2.InRange(bgr, HandbookPinColorLow, HandbookPinColorHigh, mask);
        var moments = Cv2.Moments(mask, binaryImage: true);
        // 图标约占行距平方的 1.5%，过少视为没找到（可能被悬停高亮或界面变化）
        if (moments.M00 < rowSpacing * rowSpacing * .006)
        {
            return (Math.Min(predictedX, capture.Width - 1), predictedY, false);
        }

        return (searchRect.X + moments.M10 / moments.M00, searchRect.Y + moments.M01 / moments.M00, true);
    }

    /// <summary>
    /// 等待点击定位按钮后跳转到大地图。
    /// </summary>
    /// <returns>是否已进入大地图界面。</returns>
    private async Task<bool> WaitForBigMapFromHandbook()
    {
        // 跳转大地图有翻书和加载动画
        await _runtime.Delay(1000, _ct);
        for (var attempt = 0; attempt < 15; attempt++)
        {
            using (var capture = _runtime.CaptureToRectArea())
            {
                if (Bv.IsInBigMapUi(capture))
                {
                    // 地图移动到秘境、弹出右侧面板还需要一点时间
                    await _runtime.Delay(500, _ct);
                    return true;
                }
            }

            await _runtime.Delay(300, _ct);
        }

        return false;
    }
}
