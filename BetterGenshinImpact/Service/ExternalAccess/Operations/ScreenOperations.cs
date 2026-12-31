using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Operator;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>
/// 画面中的一块区域，供看画面的操作共用。写成四个可以省略的参数而不是一个对象，因为查询参数不能表示对象。
/// </summary>
public abstract record ScreenAreaRequest
{
    /// <summary>左边。</summary>
    [Description("区域左边的横坐标，以 1920×1080 的画面为准；四个区域参数都不填时为整个画面")]
    public int? X { get; init; }

    /// <summary>上边。</summary>
    [Description("区域上边的纵坐标；不填则从画面上边开始")]
    public int? Y { get; init; }

    /// <summary>宽度。</summary>
    [Description("区域宽度；不填则到画面右边")]
    public int? Width { get; init; }

    /// <summary>高度。</summary>
    [Description("区域高度；不填则到画面下边")]
    public int? Height { get; init; }

    /// <summary>取得区域；没有填写时为 null。</summary>
    /// <param name="frame">画面。</param>
    internal ScreenArea? GetArea(GameScreenFrame frame) => frame.CreateArea(X, Y, Width, Height);
}

/// <summary>识别文字的参数。</summary>
/// <param name="Text">要找的文字。</param>
/// <param name="WaitSeconds">最多等待的时间。</param>
public sealed record ReadScreenTextRequest(
    [property: Description("只返回包含它的文字，忽略空格和大小写；不填则返回全部")] string? Text = null,
    [property: Description("没有结果时继续等待，最多等多少秒，不超过 30；不填则只看一次")] double? WaitSeconds = null) : ScreenAreaRequest;

/// <summary>找图的参数。</summary>
/// <param name="Template">模板名称。</param>
/// <param name="Threshold">相似程度要求。</param>
/// <param name="MaxCount">最多返回几处。</param>
/// <param name="WaitSeconds">最多等待的时间。</param>
public sealed record FindScreenImageRequest(
    [property: Description("模板名称，取自 screen.listTemplates，或用 screen.saveTemplate 保存")] string Template,
    [property: Description("相似程度要求，0～1；不填则使用模板自带的要求，一般为 0.8")] double? Threshold = null,
    [property: Description("最多返回几处，默认 10")] int MaxCount = 10,
    [property: Description("没有结果时继续等待，最多等多少秒，不超过 30；不填则只看一次")] double? WaitSeconds = null) : ScreenAreaRequest;

/// <summary>列出模板的参数。</summary>
/// <param name="Query">名称中的文字。</param>
public sealed record ListScreenTemplatesRequest([property: Description("只列出名称包含它的模板，不区分大小写")] string? Query = null);

/// <summary>保存模板的参数。</summary>
/// <param name="Name">名称。</param>
/// <param name="Image">图片文件。</param>
public sealed record SaveScreenTemplateRequest(
    [property: Description("模板名称，不能包含 /；同名的会被替换")] string Name,
    [property: Description("图片文件的 base64，要从 1920×1080 的画面中截取；不填则从当前画面截取，此时必须填写区域")] string? Image = null) : ScreenAreaRequest;

/// <summary>取颜色的参数。</summary>
/// <param name="X">横坐标。</param>
/// <param name="Y">纵坐标。</param>
public sealed record GetScreenColorRequest(
    [property: Description("横坐标，以 1920×1080 的画面为准")] int X,
    [property: Description("纵坐标")] int Y);

/// <summary>查找颜色的参数。</summary>
/// <param name="Color">颜色。</param>
/// <param name="Tolerance">允许的差值。</param>
/// <param name="MinSize">最小尺寸。</param>
/// <param name="MaxCount">最多返回几块。</param>
public sealed record FindScreenColorRequest(
    [property: Description("颜色，格式为 #RRGGBB；在网址中 # 写成 %23，也可以省略")] string Color,
    [property: Description("红、绿、蓝各自允许的差值，0～255，默认 10")] int Tolerance = 10,
    [property: Description("宽和高都小于它的部分视为杂点，不返回，默认 5")] int MinSize = 5,
    [property: Description("最多返回几块，默认 10")] int MaxCount = 10) : ScreenAreaRequest;

/// <summary>游戏窗口和当前界面。</summary>
/// <param name="Foreground">游戏是否在前台。</param>
/// <param name="Minimized">是否已最小化。</param>
/// <param name="Width">画面宽度，也是横坐标的最大值；16:9 时为 1920。</param>
/// <param name="Height">画面高度，也是纵坐标的最大值；16:9 时为 1080。</param>
/// <param name="Ui">当前界面；最小化时看不到，为 null。</param>
/// <param name="HasCloseButton">右上角是否有关闭按钮，此时按 Esc 可以关闭。</param>
/// <param name="HasDialog">是否有提示框或确认框。</param>
/// <param name="InDomain">是否在秘境中。</param>
public sealed record ScreenStateDto(bool Foreground, bool Minimized, int Width, int Height, GameUiCategory? Ui, bool HasCloseButton, bool HasDialog, bool InDomain);

/// <summary>可以用来找图的模板。</summary>
/// <param name="Saved">保存的模板。</param>
/// <param name="BuiltIn">软件自带的模板。</param>
public sealed record ScreenTemplatesDto(IReadOnlyList<string> Saved, IReadOnlyList<string> BuiltIn);

/// <summary>一个位置的颜色。</summary>
/// <param name="Color">颜色，格式为 #RRGGBB。</param>
public sealed record ScreenColorDto(string Color);

/// <summary>颜色的查找结果。</summary>
/// <param name="Ratio">相近的像素占查找区域的比例，0～1。</param>
/// <param name="Blocks">连在一起的各块，最大的在前。</param>
public sealed record ScreenColorBlocksDto(double Ratio, IReadOnlyList<ScreenColorBlock> Blocks);

/// <summary>看游戏画面：判断界面、识别文字、找图和取色。返回的坐标可以直接交给 <c>input.perform</c> 点击。</summary>
public sealed class ScreenOperations(GameRuntimeService runtimeService, OcrFactory ocrFactory, GameScreenTemplates templates) : IExternalOperations
{
    /// <summary>最长的等待时间，超过后调用方可能先断开。</summary>
    private const double MaxWaitSeconds = 30;

    /// <summary>等待时两次识别的间隔。</summary>
    private const int PollIntervalMs = 300;

    /// <summary>一次最多返回的数量。</summary>
    private const int MaxResultCount = 100;

    /// <summary>取得窗口和界面状态。</summary>
    [ExternalOperation("screen.getState", ExternalAccessLevel.Read,
        "查看游戏窗口和当前界面：是否在前台、是否最小化、画面大小，以及处于主界面（main）、对话（talk）、大地图（bigMap）还是其他界面（unknown）", Exposure = ExternalExposure.Public, RunsInGame = true)]
    public ScreenStateDto GetState()
    {
        var runtime = runtimeService.RequireCurrent();
        var isForeground = runtime.Window.IsForeground;
        if (runtime.Window.IsMinimized)
        {
            var (width, height) = GameScreenFrame.GetCoordinateSize(runtime.SystemInfo);
            return new ScreenStateDto(isForeground, true, width, height, null, false, false, false);
        }

        using var frame = GameScreenFrame.Capture(runtime);
        return new ScreenStateDto(isForeground, false, frame.Width, frame.Height, frame.GetUi(), frame.HasCloseButton(), frame.HasDialog(), frame.IsInDomain());
    }

    /// <summary>识别画面中的文字。</summary>
    [ExternalOperation("screen.readText", ExternalAccessLevel.Read,
        "识别游戏画面中的文字及其位置，点击时用 centerX、centerY；可以只识别一块区域、只找指定的文字，或等待文字出现。没有找到时返回空列表", Exposure = ExternalExposure.Public, RunsInGame = true)]
    public Task<IReadOnlyList<ScreenText>> ReadTextAsync(ReadScreenTextRequest request, CancellationToken ct)
        => LookAsync(frame => frame.ReadText(ocrFactory.PaddleOcr, request.GetArea(frame), request.Text), request.WaitSeconds, ct);

    /// <summary>在画面中找图。</summary>
    [ExternalOperation("screen.findImage", ExternalAccessLevel.Read,
        "在游戏画面中查找模板图片，返回相似程度和位置，最相似的在前；可以等待图片出现。没有找到时返回空列表。自带模板默认只在它平时出现的位置查找，填写区域后按区域查找", Exposure = ExternalExposure.Public, RunsInGame = true)]
    public Task<IReadOnlyList<ScreenMatch>> FindImageAsync(FindScreenImageRequest request, CancellationToken ct)
    {
        CheckRange(request.MaxCount, 1, MaxResultCount, "maxCount");
        CheckRange(request.Threshold ?? 0, 0, 1, "threshold");
        return LookAsync(frame => frame.FindTemplate(templates, request.Template, request.GetArea(frame), request.Threshold, request.MaxCount), request.WaitSeconds, ct);
    }

    /// <summary>列出模板。</summary>
    [ExternalOperation("screen.listTemplates", ExternalAccessLevel.Read, "列出可以用来找图的模板：软件自带的界面按钮和图标，以及用 screen.saveTemplate 保存的",
        Exposure = ExternalExposure.Public, RunsInGame = true)]
    public ScreenTemplatesDto ListTemplates(ListScreenTemplatesRequest request)
    {
        return new ScreenTemplatesDto(Filter(templates.SavedNames), Filter(templates.BuiltInNames));

        string[] Filter(IReadOnlyList<string> names)
            => names.Where(name => request.Query is null || name.Contains(request.Query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    /// <summary>保存模板。</summary>
    [ExternalOperation("screen.saveTemplate", ExternalAccessLevel.Control, "保存一张模板图片，供 screen.findImage 使用；只能用于这个账号，关闭游戏或退出软件后清除",
        Exposure = ExternalExposure.Public, RunsInGame = true)]
    public void SaveTemplate(SaveScreenTemplateRequest request)
    {
        using var frame = GameScreenFrame.Capture(runtimeService.RequireCurrent());
        if (request.Image is not null)
        {
            using var image = Decode(request.Image);
            templates.Save(request.Name, frame.Fit(image));
            return;
        }

        templates.Save(request.Name, frame.Copy(request.GetArea(frame) ?? throw new ArgumentException("没有提供图片时，要填写从当前画面截取的区域。")));
    }

    /// <summary>取得一个位置的颜色。</summary>
    [ExternalOperation("screen.getColor", ExternalAccessLevel.Read, "取得游戏画面中一个位置的颜色", Exposure = ExternalExposure.Public, RunsInGame = true)]
    public ScreenColorDto GetColor(GetScreenColorRequest request)
    {
        using var frame = GameScreenFrame.Capture(runtimeService.RequireCurrent());
        return new ScreenColorDto(frame.GetColor(request.X, request.Y));
    }

    /// <summary>查找颜色。</summary>
    [ExternalOperation("screen.findColor", ExternalAccessLevel.Read, "在游戏画面中查找颜色相近的部分，返回所占比例和各块的位置，最大的在前；用来判断按钮是否亮起、进度到哪里",
        Exposure = ExternalExposure.Public, RunsInGame = true)]
    public ScreenColorBlocksDto FindColor(FindScreenColorRequest request)
    {
        CheckRange(request.MaxCount, 1, MaxResultCount, "maxCount");
        CheckRange(request.Tolerance, 0, 255, "tolerance");
        using var frame = GameScreenFrame.Capture(runtimeService.RequireCurrent());
        var (ratio, blocks) = frame.FindColor(request.Color, request.Tolerance, request.GetArea(frame), request.MinSize, request.MaxCount);
        return new ScreenColorBlocksDto(ratio, blocks);
    }

    /// <summary>识别一次；没有结果时按要求继续等待，每次都重新截取画面。</summary>
    /// <param name="look">识别一帧画面。</param>
    /// <param name="waitSeconds">最多等待的时间；为 null 时只识别一次。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task<IReadOnlyList<T>> LookAsync<T>(Func<GameScreenFrame, IReadOnlyList<T>> look, double? waitSeconds, CancellationToken ct)
    {
        CheckRange(waitSeconds ?? 0, 0, MaxWaitSeconds, "waitSeconds");
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            using (var frame = GameScreenFrame.Capture(runtimeService.RequireCurrent()))
            {
                var found = look(frame);
                if (found.Count > 0 || stopwatch.Elapsed.TotalSeconds >= (waitSeconds ?? 0))
                {
                    return found;
                }
            }

            await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>检查数值范围。</summary>
    private static void CheckRange(double value, double minimum, double maximum, string name)
    {
        if (!(value >= minimum && value <= maximum))
        {
            throw new ArgumentException($"{name} 要在 {minimum}～{maximum} 之间。");
        }
    }

    /// <summary>读取 base64 图片。</summary>
    private static Mat Decode(string base64)
    {
        // 兼容网页中常用的 data:image/png;base64, 开头
        var bytes = Convert.FromBase64String(base64[(base64.IndexOf(',') + 1)..]);
        var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (image.Empty())
        {
            image.Dispose();
            throw new ArgumentException("不能读取这张图片。");
        }

        return image;
    }
}
