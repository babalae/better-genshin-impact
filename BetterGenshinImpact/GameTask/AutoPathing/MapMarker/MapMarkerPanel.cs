using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 区分标点、筛选和确认页，未知状态禁止点击。
internal enum PinState
{
    Map, Create, CreateBull, ChooseBull, ExistingBull, OpenManager, Manage, Filter, BullsOnly,
    ConfirmDelete, DeleteSuccess, Other
}

// 只有停止追踪能证明当前牛头已在追踪中。
internal enum TrackButton { Unknown, Start, Stop }

// 一帧中识别到的面板、按钮和筛选列。
internal readonly record struct PinScreen(PinState State, Point Button = default,
    TrackButton Tracking = TrackButton.Unknown, int FilterX = 0);

// 面板按钮需连续两帧确认。保存后首张地图交给导航定位，清理另行确认成功。
internal sealed class PinFlow(bool cleanup = false)
{
    public PinState Expected { get; private set; } = cleanup ? PinState.OpenManager : PinState.Create; // 下一步允许操作的面板
    public bool Finished { get; private set; } // 已提交创建或确认清理结束
    private PinScreen? _last; // 上一帧候选，用于连续确认
    private int _filterX; // 空选时识别的牛头列
    private long? _mapSince; // 成功提示消失后连续停留在地图上的起始时间

    // 筛选前必须是空选，选中后必须与此前点击的牛头图标筛选列一致。
    public bool UnsafeSelection(PinScreen screen) => cleanup &&
        (screen.State is PinState.Other or PinState.ChooseBull ||
         Expected == PinState.OpenManager && screen.State != PinState.OpenManager ||
         screen.State == PinState.OpenManager && screen.Tracking != TrackButton.Start ||
         Expected == PinState.ConfirmDelete && screen.State is not (PinState.BullsOnly or PinState.ConfirmDelete) ||
         screen.State == PinState.BullsOnly && (_filterX <= 0 || Math.Abs(screen.FilterX - _filterX) > 10) ||
         screen.State == PinState.ConfirmDelete && Expected is not (PinState.ConfirmDelete or PinState.DeleteSuccess));

    // 只在允许的状态下推进一步，避免重复点击。
    public bool Advance(PinScreen screen, long now = 0)
    {
        if (Finished) return false;
        if (Expected is not (PinState.Map or PinState.DeleteSuccess) && UnsafeSelection(screen))
        {
            _last = null;
            return false;
        }
        var state = screen.State;
        // 确认删除后可能先露出地图，再弹出成功提示。提示出现前不能把地图当成清理完成。
        if (Expected == PinState.DeleteSuccess)
        {
            if (state == PinState.DeleteSuccess) Expected = PinState.Map;
            return false;
        }
        if (cleanup && Expected == PinState.Map)
        {
            if (state != PinState.Map) _mapSince = null;
            else
            {
                _mapSince ??= now;
                Finished = now - _mapSince.Value >= 500;
            }
            return false;
        }

        var allowed = state == Expected ||
                      (Expected == PinState.Create && state == PinState.CreateBull) ||
                      (Expected == PinState.Manage && state == PinState.Filter);
        if (!allowed || (state != PinState.Map && screen.Button == default) ||
            (state == PinState.Filter && screen.FilterX <= 0))
        {
            _last = null;
            return false;
        }
        if (_last != screen)
        {
            _last = screen;
            return false;
        }

        _last = null;
        if (state == PinState.Filter) _filterX = screen.FilterX;
        if (state == PinState.CreateBull) Finished = true;
        Expected = state switch
        {
            PinState.Create => PinState.CreateBull,
            PinState.OpenManager => PinState.Manage,
            PinState.Manage => PinState.Filter,
            PinState.Filter => PinState.BullsOnly,
            PinState.BullsOnly => PinState.ConfirmDelete,
            PinState.ConfirmDelete => PinState.DeleteSuccess,
            PinState.CreateBull => PinState.Map,
            _ => throw new InvalidOperationException("标记操作状态异常")
        };
        return true;
    }
}

// 仅识别牛头相关的详情、筛选和批量操作。
internal sealed class MapMarkerPanel : IDisposable
{
    internal const int PanelTimeoutMs = 3500;
    private readonly Dictionary<string, Mat> _templates = new(); // 当前节点持有的灰度模板

    // 按需加载原始 1080p 模板。
    private Mat Template(string name)
    {
        if (!_templates.TryGetValue(name, out var mat))
        {
            mat = GameTaskManager.LoadAssetImage(@"AutoPathing\MapMarker", name + ".png", 1920, 1080, ImreadModes.Grayscale);
            _templates.Add(name, mat);
        }
        return mat;
    }

    // 连续两帧确认默认牛头后直接保存；其他类型先选第一格，再复核。
    public Task CreateBullAsync(GameRuntime runtime, int width, int height, CancellationToken ct) =>
        RunAsync(runtime, new PinFlow(), width, height, ct);

    // 列表本身不能授权删除，仍须连续确认未追踪的牛头详情。
    internal static bool IsConfirmedBlocker(PinScreen first, PinScreen second)
    {
        if (first != second || first.Button == default)
            throw new InvalidOperationException("标记详情不稳定，停止操作。");
        return first.State switch
        {
            PinState.Create or PinState.CreateBull => false,
            PinState.OpenManager when first.Tracking == TrackButton.Start => true,
            _ => throw new InvalidOperationException("无法确认唯一未追踪的旧牛头，禁止清理。")
        };
    }

    // 两帧独立确认后才选择后续流程，进入管理前仍由 PinFlow 再次验证。
    internal async Task<bool> ConfirmBlockerAsync(GameRuntime runtime, int width, int height, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        for (int attempt = 0; ; attempt++)
        {
            await runtime.Delay(400, ct);
            PinScreen first;
            using (var frame = MapMarkerNavigation.CaptureFrame(runtime, ct))
            {
                CheckFrame(runtime, frame, width, height, ct);
                first = Read(frame.CacheGreyMat, PinState.OpenManager);
            }
            await runtime.Delay(150, ct);
            using var next = MapMarkerNavigation.CaptureFrame(runtime, ct);
            CheckFrame(runtime, next, width, height, ct);
            var second = Read(next.CacheGreyMat, PinState.OpenManager);
            if (attempt != 0 || first != second || second.State != PinState.ChooseBull || second.Button == default)
                return IsConfirmedBlocker(first, second);
            // 列表仅允许选一次最上方牛头，下一轮只能接受详情。
            CheckFrame(runtime, next, width, height, ct);
            next.ClickTo(second.Button.X, second.Button.Y);
        }
    }

    // 从已验证的旧牛头详情进入按类型清理。
    public Task ClearBullsAsync(GameRuntime runtime, int width, int height, CancellationToken ct) =>
        RunAsync(runtime, new PinFlow(cleanup: true), width, height, ct);

    // 每次输入后等待游戏响应，再读取新帧。
    private async Task RunAsync(GameRuntime runtime, PinFlow flow, int width, int height, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int timeout = PanelTimeoutMs;
        var clock = Stopwatch.StartNew();
        await runtime.Delay(400, ct);
        while (!flow.Finished)
        {
            ct.ThrowIfCancellationRequested();
            using var frame = MapMarkerNavigation.CaptureFrame(runtime, ct);
            CheckFrame(runtime, frame, width, height, ct);
            var screen = Read(frame.CacheGreyMat, flow.Expected);
            if (screen.State == PinState.Map && !Bv.IsInBigMapUi(frame) &&
                flow.Expected is (PinState.Map or PinState.DeleteSuccess))
                screen = new PinScreen(PinState.Other);
            if (flow.Expected == PinState.Create && screen.State == PinState.ExistingBull)
                throw new InvalidOperationException("新建位置进入已有牛头标记详情，未通过独立校验，禁止清理。");
            if (clock.ElapsedMilliseconds >= timeout)
                throw new InvalidOperationException($"标记操作超时，等待 {flow.Expected}，最后识别到 {screen.State}。");
            // 清理过程中遇到非牛头详情、混选或筛选位置改变，禁止继续操作。
            if (flow.Expected is not (PinState.Map or PinState.DeleteSuccess) && flow.UnsafeSelection(screen))
                throw new InvalidOperationException("无法确认仅选中牛头，停止清理。");
            if (flow.Advance(screen, clock.ElapsedMilliseconds))
            {
                Logger.LogDebug("标记导航，点击 {State} {Button}", screen.State, screen.Button);
                CheckFrame(runtime, frame, width, height, ct);
                frame.ClickTo(screen.Button.X, screen.Button.Y);
                clock.Restart();
                bool deleting = screen.State == PinState.ConfirmDelete;
                // 保存后的首帧由导航直接读取，关闭超时从提交时开始计算。
                if (screen.State == PinState.CreateBull) return;
                timeout = deleting ? 8000 : PanelTimeoutMs;
                await runtime.Delay(deleting ? 130 : 400, ct);
            }
            else if (!flow.Finished)
            {
                await runtime.Delay(130, ct);
            }
        }
    }

    // 点击前确认窗口、尺寸和任务状态。
    internal static void CheckFrame(GameRuntime runtime, ImageRegion frame, int width, int height, CancellationToken ct)
    {
        MapMarkerNavigation.CheckBinding(runtime, ct);
        if (RunnerContext.Instance.IsSuspend || ChatUiHotkeyGuard.ShouldBlockHotkey(null))
            throw new InvalidOperationException("操作暂停或游戏进入聊天界面。");
        if (!runtime.Window.IsAlive || frame.Width != width || frame.Height != height ||
            runtime.Window.RequiresForeground && !runtime.Window.IsForeground)
            throw new InvalidOperationException("游戏窗口变化或失去焦点，停止操作。");
    }

    // 仅在预期的界面区域匹配操作按钮。
    public PinScreen Read(Mat gray, PinState expected = PinState.Map, bool stopping = false)
    {
        var scale = Math.Min(gray.Width / 1920d, 1);
        using var resized = new Mat();
        if (scale != 1)
            Cv2.Resize(gray, resized, new Size((int)Math.Round(gray.Width / scale), (int)Math.Round(gray.Height / scale)));
        var image = scale == 1 ? gray : resized;
        int w = image.Width, h = image.Height;

        Point Button(int x, int y) => new((int)Math.Round(x * scale), (int)Math.Round(y * scale));

        Point? FindAt(string name, int x, int y, int dx = 10, int dy = 9)
        {
            var template = Template(name);
            var rect = new Rect(x - dx - template.Width / 2, y - dy - template.Height / 2,
                template.Width + 2 * dx, template.Height + 2 * dy) & new Rect(0, 0, w, h);
            if (rect.Width < template.Width || rect.Height < template.Height) return null;
            using var crop = new Mat(image, rect);
            using var scores = new Mat();
            Cv2.MatchTemplate(crop, template, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out var score, out _, out var at);
            return score >= .88 ? new Point(rect.X + at.X + template.Width / 2, rect.Y + at.Y + template.Height / 2) : null;
        }

        bool Find(string name, int x, int y, int dx = 10, int dy = 9) => FindAt(name, x, y, dx, dy) != null;

        if (Find("PinDeleteSuccess", w / 2, h / 2, 12, 20))
            return new(PinState.DeleteSuccess);
        if (Find("PinDeleteDialog", w / 2, h / 2 - 237))
            return new PinScreen(PinState.ConfirmDelete, Button(w / 2 + 220, h / 2 + 217));

        if (Find("PinBatch", w - 307, h - 60))
        {
            var empty = Find("PinNone", 209, h - 49, 4, 5);
            // 按数量排序，不能假定牛头固定在第几列。
            int half = (w - 390) / 2;
            // PinBullFilterOn 包含高亮的牛头主体，其他类型不得同时高亮。
            var selected = FindAt("PinBullFilterOn", 360 + half, h - 164, half, 6);
            if (selected is { } chip && !empty && expected is (PinState.BullsOnly or PinState.ConfirmDelete))
            {
                // 核对高亮位置，其他类型的按钮背景都必须是深色。
                int selectedCount = 0;
                for (int x = 425; x < w - 50; x += 166)
                {
                    // 兼顾抗锯齿和数字遮挡，除中心点外还核对上下两条背景带。
                    bool bright = image.At<byte>(h - 164, x) > 175 ||
                                  image.At<byte>(h - 178, x) > 175 && image.At<byte>(h - 150, x) > 175;
                    // 数字可能覆盖采样点。大面积亮色同样视为选中，混选时拒绝提交。
                    using var band = new Mat(image, new Rect(x - 18, h - 181, 36, 34));
                    if (!bright && Cv2.Mean(band).Val0 <= 160) continue;
                    if (Math.Abs(x - chip.X - 43) >= 20) return new(PinState.Other);
                    selectedCount++;
                }
                if (selectedCount != 1) return new(PinState.Other);
                return new PinScreen(PinState.BullsOnly, Button(w - 190, h - 60), FilterX: chip.X);
            }
            if (!empty || selected != null) return new(PinState.Other);
            var bull = FindAt("PinFilterBull", 360 + half, h - 163, half, 7);
            return bull is { } filter
                ? new PinScreen(PinState.Filter, Button(filter.X, filter.Y), FilterX: filter.X)
                : new PinScreen(PinState.Manage, Button(w - 440, h - 60));
        }

        // 不处理神像详情，避免把传送或神像追踪当成牛头追踪。
        if (Find("PinStatueTitle", w - 371, 36, 28, 12)) return new(PinState.Other);
        if (Find("PinManage", w - 46, h - 149))
        {
            bool bull = Find("PinBullChosen", w - 429, 135);
            if (Find("PinExisting", w - 448, h - 72))
            {
                if (!bull) return new(PinState.Other);
                // 批量管理和追踪共用牛头详情，两个入口的点击位置不同。
                // “停止追踪”也含有“追踪”二字，先识别完整按钮。
                int x = w - 108, y = h - 72;
                if (FindAt("StopTracking", x, y, 16, 12) is { } stop)
                    return expected == PinState.OpenManager ? new(PinState.Other) :
                        new(PinState.ExistingBull, stopping ? Button(stop.X, stop.Y) : default, TrackButton.Stop);
                if (Find("PinTrack", x, y, 12, 10))
                    return expected == PinState.OpenManager
                        ? new(PinState.OpenManager, Button(w - 46, h - 149), TrackButton.Start)
                        : new(PinState.ExistingBull, Button(x, y), TrackButton.Start);
                if (expected == PinState.OpenManager) return new(PinState.Other);
                return new(PinState.ExistingBull);
            }
            if (!Find("PinCreate", w - 228, h - 72)) return new(PinState.Other);
            return bull ? new(PinState.CreateBull, Button(w - 228, h - 72)) : new(PinState.Create, Button(w - 429, 135));
        }

        if (expected is PinState.Map or PinState.ExistingBull or PinState.OpenManager)
        {
            // 地图搜索已判定唯一才会开始追踪。追踪、停追和清理都只选择最上方牛头。
            var template = Template("PinChoiceBull");
            var roi = new Rect(w - 623 - template.Width / 2 - 12, 100, template.Width + 24, h - 200);
            if (roi.Height < template.Height || roi.X < 0) return new(PinState.Other);
            using var strip = new Mat(image, roi);
            var rows = MatchTemplateHelper.MatchOnePicForOnePic(strip, template, threshold: .86);
            foreach (var row in rows.OrderBy(r => r.Y))
            {
                int y = roi.Y + row.Y + row.Height / 2;
                int labelX = w - 564 + row.X - 12;
                // 地图本身也可能有牛头落在这一列，右侧必须同时存在选项文字。
                using var label = new Mat(image, new Rect(labelX - 30, y - 16, 60, 32));
                using var white = new Mat();
                Cv2.InRange(label, new Scalar(210), new Scalar(255), white);
                if (Cv2.CountNonZero(white) < 40) continue;
                // 定位前已有列表时不能点击地图。
                if (expected == PinState.Map) return new(PinState.Other);
                return new(PinState.ChooseBull, Button(labelX, y));
            }
        }
        return new(PinState.Map);
    }

    // 释放本节点加载的模板。
    public void Dispose()
    {
        foreach (var template in _templates.Values) template.Dispose();
        _templates.Clear();
    }
}
