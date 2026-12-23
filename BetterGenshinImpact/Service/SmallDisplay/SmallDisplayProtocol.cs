using BetterGenshinImpact.Core.Config;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;

namespace BetterGenshinImpact.Service.SmallDisplay;

/// <summary>封装 SD2 状态数据及屏幕中文标题的单色字模。</summary>
internal static class SmallDisplayProtocol
{
    /// <summary>固件状态页的标题尺寸。</summary>
    private const int Width = 216;
    private const int Height = 56;

    /// <summary>把当前状态和电脑当地时间打包成兼容 SD2 v1 的消息。</summary>
    internal static string Build(AllConfig config, SmallDisplayWork? work, string? titleBitmap, DateTimeOffset time)
    {
        var flags = (config.AutoPickConfig.Enabled ? 1 : 0)
                    | (config.AutoSkipConfig.Enabled ? 2 : 0)
                    | (config.AutoSkipConfig.AutoHangoutEventEnabled ? 4 : 0)
                    | (config.AutoFishingConfig.Enabled ? 8 : 0)
                    | (config.QuickTeleportConfig.Enabled ? 16 : 0);
        var payload = new Dictionary<string, object>
        {
            ["state"] = work is null ? "idle" : "running",
            ["elapsedSeconds"] = work is null ? 0 : (int)Math.Min(
                Stopwatch.GetElapsedTime(work.StartedAt).TotalSeconds, 7 * 86400),
            ["overlayFlags"] = flags,
            ["unixTime"] = time.ToUnixTimeSeconds(),
            ["utcOffsetMinutes"] = (int)time.Offset.TotalMinutes
        };
        if (work?.ActionId is not null) payload["actionId"] = work.ActionId;
        if (titleBitmap is not null) payload["titleBitmap"] = titleBitmap;
        return JsonConvert.SerializeObject(payload);
    }

    /// <summary>在电脑端绘制任务名与来源，长标题在显示区域内省略。</summary>
    internal static string RenderTitle(SmallDisplayWork work)
    {
        using var bitmap = new Bitmap(Width, Height);
        using var graphics = Graphics.FromImage(bitmap);
        using var sourceFont = new Font("Microsoft YaHei UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        using var titleFont = new Font("Microsoft YaHei UI", 21, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        graphics.PageUnit = GraphicsUnit.Pixel;
        graphics.Clear(Color.Black);
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(work.Source, sourceFont, Brushes.White, new RectangleF(8, 1, 202, 17), format);
        graphics.DrawString(work.Title, titleFont, Brushes.White, new RectangleF(8, 21, 202, 32), format);
        var bits = new byte[Width * Height / 8];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            if (bitmap.GetPixel(x, y).R >= 110)
                bits[y * (Width / 8) + x / 8] |= (byte)(0x80 >> (x % 8));
        }
        return Convert.ToBase64String(bits);
    }
}
